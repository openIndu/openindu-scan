using System.Net;
using System.Security.Cryptography;
using System.Text;
using OpenIndu.Scan.Core;
using Xunit;

namespace OpenIndu.Scan.Tests;

public sealed class WebhookTests
{
    private sealed class Receiver : HttpMessageHandler
    {
        public List<(string Method, string? Event, string? Delivery, string? Signature, string? Token, string Body)> Calls { get; } = [];
        public Func<int, HttpStatusCode> Respond { get; set; } = _ => HttpStatusCode.OK;
        public bool AlwaysTimeout { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string? Header(string name) => request.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
            Calls.Add((request.Method.Method, Header("X-OpenIndu-Event"), Header("X-OpenIndu-Delivery"),
                Header("X-OpenIndu-Signature-256"), Header("X-OpenIndu-Token"), await request.Content!.ReadAsStringAsync(token)));
            if (AlwaysTimeout) await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(Respond(Calls.Count)) { Content = new StringContent("") };
        }
    }

    private static string Signature(string secret, string body) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    [Fact]
    public async Task Event_IsSigned_RetriedAfterFailure_AndEveryAttemptIsRecorded()
    {
        var (db, file) = NewDatabase();
        try
        {
            var config = new WebhookConfig { Enabled = true, Url = "http://127.0.0.1/hook", Secret = "s3cret-secret" };
            var receiver = new Receiver { Respond = call => call == 1 ? HttpStatusCode.InternalServerError : HttpStatusCode.OK };
            using var dispatcher = new WebhookDispatcher(db, () => config, receiver);
            Assert.True(dispatcher.Publish(WebhookDispatcher.ScanRecorded, new { barcode = "PART-1" }));
            Assert.Equal(1, dispatcher.FlushQueue());
            Assert.Empty(receiver.Calls); // 入库不发网络请求,重试和记录都交给后台

            var delivery = Assert.Single(db.DueWebhookDeliveries(10));
            await dispatcher.DeliverAsync(delivery, config, CancellationToken.None);
            Assert.Equal((1, "Pending", "HTTP 500"), (delivery.Attempts, delivery.Status, delivery.LastError));
            Assert.True(delivery.NextAttemptAt > DateTime.Now.AddSeconds(5));
            Assert.Empty(db.DueWebhookDeliveries(10)); // 没到重试时间

            delivery.NextAttemptAt = DateTime.Now;
            db.UpdateWebhookDelivery(delivery);
            delivery = Assert.Single(db.DueWebhookDeliveries(10));
            await dispatcher.DeliverAsync(delivery, config, CancellationToken.None);
            Assert.Equal((2, "Delivered", ""), (delivery.Attempts, delivery.Status, delivery.LastError));
            Assert.NotNull(delivery.DeliveredAt);

            var first = receiver.Calls[0];
            Assert.Equal(("POST", "scan.recorded"), (first.Method, first.Event));
            Assert.Equal(delivery.DeliveryId, first.Delivery);
            Assert.Null(first.Token);
            Assert.Equal(Signature("s3cret-secret", first.Body), first.Signature);
            Assert.Contains("\"event\":\"scan.recorded\"", first.Body);
            Assert.Contains("\"data\":{\"barcode\":\"PART-1\"}", first.Body);
            Assert.Contains("\"sourceId\":", first.Body);
            Assert.Equal((first.Delivery, first.Signature), (receiver.Calls[1].Delivery, receiver.Calls[1].Signature)); // 重试用同一个投递号和同一份内容
        }
        finally { Cleanup(file); }
    }

    [Fact]
    public async Task TokenAuth_SendsTheTokenInsteadOfASignature()
    {
        var (db, file) = NewDatabase();
        try
        {
            var config = new WebhookConfig { Enabled = true, Url = "http://10.0.0.1/hook", AuthType = "Token", Secret = "shared-pass", Events = [WebhookDispatcher.PlcAlarm] };
            var receiver = new Receiver();
            using var dispatcher = new WebhookDispatcher(db, () => config, receiver);
            dispatcher.Publish(WebhookDispatcher.PlcAlarm, new { message = "记录 7 已保存，远端未确认" });
            dispatcher.FlushQueue();
            await dispatcher.DeliverAsync(Assert.Single(db.DueWebhookDeliveries(10)), config, CancellationToken.None);
            var call = Assert.Single(receiver.Calls);
            Assert.Equal(("plc.alarm", "shared-pass"), (call.Event, call.Token));
            Assert.Null(call.Signature);
            Assert.Contains("远端未确认", call.Body);
        }
        finally { Cleanup(file); }
    }

    [Fact]
    public void OnlySubscribedEvents_ArePublished()
    {
        var (db, file) = NewDatabase();
        try
        {
            var config = new WebhookConfig { Enabled = true, Url = "http://10.0.0.1/hook", Events = [WebhookDispatcher.PlcAlarm] };
            using var dispatcher = new WebhookDispatcher(db, () => config, new Receiver());
            Assert.False(dispatcher.Publish(WebhookDispatcher.ScanRecorded, new { }));
            Assert.True(dispatcher.Publish(WebhookDispatcher.PlcAlarm, new { }));
            config.Enabled = false;
            Assert.False(dispatcher.Publish(WebhookDispatcher.PlcAlarm, new { }));
        }
        finally { Cleanup(file); }
    }

    [Fact]
    public async Task GivingUp_OnlyHappensOnPermanentFailures()
    {
        var (db, file) = NewDatabase();
        try
        {
            var config = new WebhookConfig { Enabled = true, Url = "http://10.0.0.1/hook" };
            var receiver = new Receiver { Respond = _ => HttpStatusCode.ServiceUnavailable };
            using var dispatcher = new WebhookDispatcher(db, () => config, receiver);
            dispatcher.Publish(WebhookDispatcher.ScanRecorded, new { });
            dispatcher.FlushQueue();
            var delivery = Assert.Single(db.DueWebhookDeliveries(10));
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                await dispatcher.DeliverAsync(delivery, config, CancellationToken.None);
                Assert.Equal((attempt, "Pending"), (delivery.Attempts, delivery.Status));
                delivery.NextAttemptAt = DateTime.Now;
                db.UpdateWebhookDelivery(delivery);
            }
            // 第 5 次及以后:网络类失败仍然保持待重试,间隔封顶在 MaxBackoffMinutes
            await dispatcher.DeliverAsync(delivery, config, CancellationToken.None);
            Assert.Equal(("Pending", 5), (delivery.Status, delivery.Attempts));
            // 退避封顶:第 5 次失败后,下次重试安排在 MaxBackoffMinutes 之后
            var backoff = TimeSpan.FromMinutes(WebhookDispatcher.MaxBackoffMinutes);
            Assert.True(delivery.NextAttemptAt - DateTime.Now >= backoff - TimeSpan.FromSeconds(10),
                $"next attempt in {(delivery.NextAttemptAt - DateTime.Now).TotalMinutes:F1} min, expected >= {WebhookDispatcher.MaxBackoffMinutes}");
        }
        finally { Cleanup(file); }
    }

    [Fact]
    public async Task Receiving_EnduredOutage_KeepsRetryingInsteadOfFailing()
    {
        // CIM 删除后,Webhook 是唯一的对外推送。接收端长时间不可用时不再放弃,
        // 而是按退避节奏一直重试,直到对端恢复——接住原来 CIM"永远补发"的职责。
        var (db, file) = NewDatabase();
        try
        {
            var config = new WebhookConfig { Enabled = true, Url = "http://10.0.0.1/hook" };
            var attempts = 0;
            var receiver = new Receiver { Respond = call => ++attempts >= 12 ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable };
            using var dispatcher = new WebhookDispatcher(db, () => config, receiver);
            dispatcher.Publish(WebhookDispatcher.ScanRecorded, new { });
            dispatcher.FlushQueue();
            var delivery = Assert.Single(db.DueWebhookDeliveries(10));
            for (var round = 1; round <= 20; round++)
            {
                await dispatcher.DeliverAsync(delivery, config, CancellationToken.None);
                if (delivery.Status == WebhookDelivery.Delivered) break;
                Assert.Equal(WebhookDelivery.Pending, delivery.Status); // 5 次之后也不许变 Failed
                delivery.NextAttemptAt = DateTime.Now;
                db.UpdateWebhookDelivery(delivery);
            }
            Assert.Equal(WebhookDelivery.Delivered, delivery.Status);
            Assert.True(delivery.Attempts >= 12, $"expected at least 12 attempts, got {delivery.Attempts}");
            // 成功之后不再安排下一次重试
            Assert.NotNull(delivery.DeliveredAt);
            Assert.True(delivery.DeliveredAt <= DateTime.Now);
        }
        finally { Cleanup(file); }
    }

    [Fact]
    public async Task PermanentFailures_StillStopInsteadOfLoopingForever()
    {
        // 网络类失败一直重试;但"配置不可用"这类永久性失败仍然直接判失败,不无限排队
        var (db, file) = NewDatabase();
        try
        {
            var config = new WebhookConfig { Enabled = true, Url = "http://10.0.0.1/hook" };
            var receiver = new Receiver();
            using var dispatcher = new WebhookDispatcher(db, () => config, receiver);
            dispatcher.Publish(WebhookDispatcher.ScanRecorded, new { });
            dispatcher.FlushQueue();
            var delivery = Assert.Single(db.DueWebhookDeliveries(10));
            config.Url = "ftp://10.0.0.1/hook";
            await dispatcher.DeliverAsync(delivery, config, CancellationToken.None);
            Assert.Equal(WebhookDelivery.Failed, delivery.Status);
            Assert.Equal(1, delivery.Attempts);
        }
        finally { Cleanup(file); }
    }

    [Fact]
    public async Task DisabledWebhook_OrUnusableAddress_EndsAsFailedWithAReason_NotAnEndlessQueue()
    {
        var (db, file) = NewDatabase();
        try
        {
            var config = new WebhookConfig { Enabled = true, Url = "ftp://10.0.0.1/hook" };
            var receiver = new Receiver();
            using var dispatcher = new WebhookDispatcher(db, () => config, receiver);
            dispatcher.Publish(WebhookDispatcher.ScanRecorded, new { });
            dispatcher.FlushQueue();
            var delivery = Assert.Single(db.DueWebhookDeliveries(10));
            await dispatcher.DeliverAsync(delivery, config, CancellationToken.None);
            Assert.Equal("Failed", delivery.Status);
            Assert.Contains("HTTP", delivery.LastError);
            Assert.Empty(receiver.Calls);

            config.Url = "http://10.0.0.1/hook";
            dispatcher.Publish(WebhookDispatcher.ScanRecorded, new { });
            config.Enabled = false; // 入队之后才被停用:这一条留在队列里,不再发送
            dispatcher.FlushQueue();
            delivery = db.DueWebhookDeliveries(10).Single(item => item.Status == "Pending");
            await dispatcher.DeliverAsync(delivery, config, CancellationToken.None);
            Assert.Contains("未启用", delivery.LastError);
            Assert.Empty(receiver.Calls);
        }
        finally { Cleanup(file); }
    }

    [Fact]
    public async Task Timeout_IsReportedAndDoesNotHang()
    {
        var (db, file) = NewDatabase();
        try
        {
            var config = new WebhookConfig { Enabled = true, Url = "http://10.0.0.1/hook" };
            var receiver = new Receiver { AlwaysTimeout = true };
            using var dispatcher = new WebhookDispatcher(db, () => config, receiver, TimeSpan.FromMilliseconds(300));
            dispatcher.Publish(WebhookDispatcher.ScanRecorded, new { });
            dispatcher.FlushQueue();
            var delivery = Assert.Single(db.DueWebhookDeliveries(10));
            await dispatcher.DeliverAsync(delivery, config, CancellationToken.None);
            Assert.Equal(("Pending", 1), (delivery.Status, delivery.Attempts));
            Assert.Contains("TaskCanceled", delivery.LastError);
        }
        finally { Cleanup(file); }
    }

    private static (Database, string) NewDatabase()
    {
        var file = Path.Combine(Path.GetTempPath(), $"webhook-{Guid.NewGuid():N}.db");
        return (new Database(file), file);
    }

    private static void Cleanup(string file)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(file);
    }
}
