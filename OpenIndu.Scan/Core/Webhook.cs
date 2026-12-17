using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Core;

/// <summary>一次 Webhook 投递及其结果,保存在数据库里供查询。</summary>
public sealed class WebhookDelivery
{
    public const string Pending = "Pending", Delivered = "Delivered", Failed = "Failed";

    public long Id { get; set; }
    /// <summary>投递号:同一次投递的每次重试都带着它,接收端可以据此去重。</summary>
    public string DeliveryId { get; set; } = Guid.NewGuid().ToString("N");
    public string Event { get; set; } = "";
    public string Payload { get; set; } = "";
    /// <summary>Pending = 等待投递或等待重试;Delivered = 对端已确认;Failed = 重试用尽或配置不可用。</summary>
    public string Status { get; set; } = Pending;
    public int Attempts { get; set; }
    public string LastError { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
}

/// <summary>
/// Webhook 事件推送:订阅的事件发生时立即向配置的地址发 HTTP POST(JSON),对端回 2xx 才算送达,
/// 失败后按 10 秒、1 分钟、5 分钟、30 分钟重试,每次投递都留记录。
/// 鉴权方式参照 GitCode 的 WebHook:签名密钥(HMAC-SHA256,放在 X-OpenIndu-Signature-256)或固定令牌(X-OpenIndu-Token)。
/// 发事件只入队,不做网络操作,不会拖慢扫码。
/// </summary>
public sealed class WebhookDispatcher : IDisposable
{
    public const string ScanRecorded = "scan.recorded";
    public const string PlcAlarm = "plc.alarm";
    public const string Test = "webhook.test";
    public static readonly string[] KnownEvents = [ScanRecorded, PlcAlarm];

    /// <summary>重试间隔逐步退避,封顶在这个值:10 秒、1 分钟、5 分钟、30 分钟、之后每 60 分钟一次。</summary>
    public const int MaxBackoffMinutes = 60;
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30)];
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static DateTime _lastErrorLog = DateTime.MinValue;

    /// <summary>
    /// 投递时发现事件推送已被停用。用独立的异常类型(而不是某段消息文字)来识别这种永久性失败,
    /// 这样界面的多语言不会影响"要不要继续重试"的判断。
    /// </summary>
    private sealed class DisabledException : IOException;

    private readonly Database _db;
    private readonly Func<WebhookConfig> _settings;
    private readonly HttpClient _client;
    private readonly string _source;
    private readonly Channel<WebhookDelivery> _queue = Channel.CreateBounded<WebhookDelivery>(10000);
    private readonly CancellationTokenSource _stop = new();
    private Task? _worker;

    internal WebhookDispatcher(Database db, Func<WebhookConfig> settings, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _db = db;
        _settings = settings;
        _client = handler == null ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) : new HttpClient(handler);
        _client.Timeout = timeout ?? TimeSpan.FromSeconds(10);
        _source = db.CimSourceId();
    }

    internal static Uri Endpoint(WebhookConfig config)
    {
        if (!Uri.TryCreate(config.Url.Trim(), UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme is not ("http" or "https") || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException(Tr("Webhook 地址必须是完整的 HTTP/HTTPS 地址，不能包含账号密码或片段"));
        return endpoint;
    }

    /// <summary>发一个事件:只有开启并订阅了该事件才会入队。</summary>
    internal bool Publish(string eventName, object data)
    {
        var config = _settings();
        if (!config.Enabled || !config.Events.Contains(eventName)) return false;
        return Enqueue(eventName, data);
    }

    /// <summary>发一条测试事件,不受事件订阅限制(设置页的「发送测试事件」)。</summary>
    internal bool PublishTest()
    {
        if (!_settings().Enabled) return false;
        return Enqueue(Test, new { message = "openIndu Scan Webhook 测试事件" });
    }

    private bool Enqueue(string eventName, object data)
    {
        var deliveryId = Guid.NewGuid().ToString("N");
        var delivery = new WebhookDelivery
        {
            DeliveryId = deliveryId,
            Event = eventName,
            CreatedAt = DateTime.Now,
            NextAttemptAt = DateTime.Now,
            Payload = JsonSerializer.Serialize(new
            {
                schemaVersion = 1, @event = eventName, deliveryId,
                sourceId = _source, time = DateTime.Now.ToString("O"), data,
            }, Json),
        };
        if (_queue.Writer.TryWrite(delivery)) return true;
        Error($"Webhook 队列已满，丢弃事件 {eventName}");
        return false;
    }

    /// <summary>把队列里的事件写进数据库。后台循环会调用;测试里也用它把入队的事件落库。</summary>
    internal int FlushQueue()
    {
        var count = 0;
        while (_queue.Reader.TryRead(out var delivery))
        {
            try
            {
                _db.InsertWebhookDelivery(delivery);
                count++;
            }
            catch (Exception ex) { Error($"Webhook 事件入库失败：{ex.Message}"); }
        }
        return count;
    }

    internal void Start() => _worker ??= Task.Run(() => RunAsync(_stop.Token));

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                FlushQueue();
                foreach (var delivery in _db.DueWebhookDeliveries(20))
                {
                    token.ThrowIfCancellationRequested();
                    await DeliverAsync(delivery, _settings(), token).ConfigureAwait(false);
                }
                await Task.Delay(1000, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Error($"Webhook 推送循环异常：{ex.Message}");
                try { await Task.Delay(2000, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>
    /// 投递一次并记录结果。成功标记送达;"配置不可用"这类永久性失败直接判失败;
    /// 网络类失败(对端挂了、超时、5xx)不放弃:按退避节奏一直重试,封顶 MaxBackoffMinutes——
    /// 这是唯一对外推送渠道,要接住原来 CIM 同步"永远补发"的职责。
    /// </summary>
    internal async Task DeliverAsync(WebhookDelivery delivery, WebhookConfig config, CancellationToken token)
    {
        delivery.Attempts++;
        var permanent = false;
        try
        {
            if (!config.Enabled) throw new DisabledException();
            using var request = Build(delivery, config);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is < 200 or >= 300) throw new IOException($"HTTP {(int)response.StatusCode}");
            delivery.Status = WebhookDelivery.Delivered;
            delivery.LastError = "";
            delivery.DeliveredAt = DateTime.Now;
            if (delivery.Attempts > 1) Logger.Ok($"Webhook 推送恢复({delivery.Event})");
        }
        catch (ArgumentException ex)
        {
            permanent = true;
            delivery.LastError = TrF("地址无效：{0}", ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            // 自己抛出的 IOException 只带原因(推送已停用 / HTTP 状态码);别的异常带上类型名
            var disabled = ex is DisabledException;
            var own = disabled || (ex is IOException && ex.Message.StartsWith("HTTP ", StringComparison.Ordinal));
            permanent = disabled;
            delivery.LastError = disabled ? Tr("Webhook 未启用") : own ? ex.Message : $"{ex.GetType().Name} {ex.Message}".TrimEnd();
        }
        if (delivery.Status != WebhookDelivery.Delivered)
        {
            if (permanent)
            {
                delivery.Status = WebhookDelivery.Failed;
                Error($"Webhook 推送失败({delivery.Event})：{delivery.LastError}");
            }
            else
            {
                var delay = delivery.Attempts <= RetryDelays.Length
                    ? RetryDelays[delivery.Attempts - 1]
                    : TimeSpan.FromMinutes(MaxBackoffMinutes);
                delivery.NextAttemptAt = DateTime.Now + delay;
                if (delivery.Attempts == 1) Error($"Webhook 推送失败({delivery.Event})：{delivery.LastError}，稍后重试");
            }
        }
        _db.UpdateWebhookDelivery(delivery);
    }

    private HttpRequestMessage Build(WebhookDelivery delivery, WebhookConfig config)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(config))
        {
            Content = new StringContent(delivery.Payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("User-Agent", "openIndu-Scan-Webhook/1.0");
        request.Headers.TryAddWithoutValidation("X-OpenIndu-Event", delivery.Event);
        request.Headers.TryAddWithoutValidation("X-OpenIndu-Delivery", delivery.DeliveryId);
        if (config.Secret.Length > 0)
        {
            if (config.AuthType == "Token") request.Headers.TryAddWithoutValidation("X-OpenIndu-Token", config.Secret);
            else if (config.AuthType != "None")
                request.Headers.TryAddWithoutValidation("X-OpenIndu-Signature-256", "sha256=" + Convert.ToHexString(
                    HMACSHA256.HashData(Encoding.UTF8.GetBytes(config.Secret), Encoding.UTF8.GetBytes(delivery.Payload))).ToLowerInvariant());
        }
        return request;
    }

    /// <summary>推送失败按分钟限频记日志,对端不可达时不会刷屏。</summary>
    private static void Error(string message)
    {
        if ((DateTime.Now - _lastErrorLog).TotalSeconds < 60) return;
        _lastErrorLog = DateTime.Now;
        Logger.Error(message);
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (_worker is null || _worker.IsCompleted)
        {
            _client.Dispose();
            _stop.Dispose();
        }
        else
        {
            _ = _worker.ContinueWith(_ =>
            {
                _client.Dispose();
                _stop.Dispose();
            }, TaskScheduler.Default);
        }
    }
}
