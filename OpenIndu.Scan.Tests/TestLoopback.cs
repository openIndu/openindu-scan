using System.Net;
using System.Net.Sockets;

namespace OpenIndu.Scan.Tests;

/// <summary>
/// 回环测试用的对端工具:在本机监听并把每条连接交给脚本处理,以及几种协议报文的读取方法。
/// 用法:<c>using static OpenIndu.Scan.Tests.TestLoopback;</c>
/// </summary>
internal static class TestLoopback
{
    internal static async Task<byte[]> ReadExactlyAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (n <= 0) throw new IOException("对端已关闭连接");
            read += n;
        }
        return buffer;
    }

    /// <summary>读一条带 TPKT 头的报文(S7 专用):4 字节头,总长度在第 3、4 字节。</summary>
    internal static async Task<byte[]> ReadTpktFrameAsync(NetworkStream stream)
    {
        var header = await ReadExactlyAsync(stream, 4, CancellationToken.None);
        var body = await ReadExactlyAsync(stream, ((header[2] << 8) | header[3]) - 4, CancellationToken.None);
        return [.. header, .. body];
    }

    /// <summary>读一条 MC 3E / SLMP 帧:9 字节副头部,数据段长度在第 8、9 字节。</summary>
    internal static async Task<byte[]> ReadMcFrameAsync(NetworkStream stream)
    {
        var header = await ReadExactlyAsync(stream, 9, CancellationToken.None);
        var body = await ReadExactlyAsync(stream, header[7] | (header[8] << 8), CancellationToken.None);
        return [.. header, .. body];
    }

    /// <summary>读一条 Modbus TCP 报文:7 字节 MBAP(事务号 2、协议号 2、长度 2、单元 ID 1),长度含单元 ID。</summary>
    internal static async Task<byte[]> ReadModbusFrameAsync(NetworkStream stream)
    {
        var header = await ReadExactlyAsync(stream, 7, CancellationToken.None);
        var body = await ReadExactlyAsync(stream, ((header[4] << 8) | header[5]) - 1, CancellationToken.None);
        return [.. header, .. body];
    }

    /// <summary>按请求的 MBAP 头构造 Modbus 响应:事务号与单元 ID 回显,长度按 PDU 重算。</summary>
    internal static byte[] ModbusReply(byte[] request, params byte[] pdu) =>
        [request[0], request[1], 0, 0, 0, (byte)(pdu.Length + 1), request[6], .. pdu];

    /// <summary>
    /// 假 PLC 要主动断开时先调用它:把已发送的数据发完再发结束标志。
    /// 直接释放连接会强制复位,对端还没来得及读的响应可能被清掉,测试就会时过时不过。
    /// </summary>
    internal static void CloseGracefully(NetworkStream stream)
    {
        try { stream.Socket.Shutdown(SocketShutdown.Send); } catch { }
    }

    /// <summary>在回环地址上监听,每条连接交给脚本处理;对端关闭或监听停止都静默结束。</summary>
    internal sealed class LoopbackPeer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public LoopbackPeer(Func<int, NetworkStream, Task> serve)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                var connection = 0;
                while (true)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(); }
                    catch (SocketException) { return; }
                    catch (ObjectDisposedException) { return; }
                    using (client)
                    {
                        var index = connection++;
                        try { await serve(index, client.GetStream()); }
                        catch (IOException) { }
                        catch (SocketException) { }
                    }
                }
            });
        }

        public void Dispose() => _listener.Stop();
    }
}
