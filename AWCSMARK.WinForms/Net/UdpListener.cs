using System.Net;
using System.Net.Sockets;
using System.Text;
using AWCSMARK.Core;

namespace AWCSMARK.Net;

/// <summary>
/// 本地 UDP 监听：接收 DCS World 导出的本机飞行数据（对应 Python 版 network/udp_listener.py）。
/// 数据格式（17 字段，AWCSMARK.lua v2）：
/// timestamp,x,y,z,heading,pitch,bank,lat,long,height,altBar,altRad,trueAirSpeed,indicatedAirSpeed,velX,velY,velZ，
/// 向后兼容旧格式（10 字段）。
/// 事件在后台线程触发，订阅方需自行切回 UI 线程。
/// </summary>
public sealed class UdpListener : IDisposable
{
    /// <summary>Receive 超时（毫秒），用于周期性检查运行标志。对应 settimeout(0.5)。</summary>
    private const int ReceiveTimeoutMs = 500;

    private readonly int _port;
    private readonly object _sync = new();
    private UdpClient _client;
    private Thread _thread;
    private int _generation;          // 每次 Start 递增，用来识别“上一轮”的线程
    private volatile bool _running;
    private bool _disposed;

    /// <summary>监听端口，默认 12345（AWCSMARK.lua）；CCIP 用 42700。</summary>
    public UdpListener(int port = Constants.UdpListenPort)
    {
        _port = port;
    }

    /// <summary>收到一条 UDP 报文（已 UTF-8 解码并 Trim）。</summary>
    public event EventHandler<string> MessageReceived;

    /// <summary>启动监听（内部起后台线程，立即返回）。对应 start_listening。</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(UdpListener));
            if (_running) return;

            _generation++;
            int generation = _generation;
            _running = true;
            _thread = new Thread(() => ListenLoop(generation))
            {
                IsBackground = true,
                Name = "UdpListener",
            };
            _thread.Start();
        }
    }

    /// <summary>停止监听（可跨线程调用）。对应 stop_listening / stop。</summary>
    public void Stop()
    {
        _running = false;

        // 关闭 socket 以中断阻塞中的 Receive，触发线程退出。
        UdpClient client;
        lock (_sync) client = _client;
        if (client != null)
        {
            try { client.Close(); }
            catch (Exception) { /* 已被关闭 */ }
        }
    }

    /// <summary>释放：停止监听并等待后台线程退出（最多 1 秒）。</summary>
    public void Dispose()
    {
        Thread thread;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            thread = _thread;
        }

        Stop();

        if (thread != null && thread.IsAlive && thread != Thread.CurrentThread)
        {
            try { thread.Join(1000); }
            catch (Exception) { /* 忽略 */ }
        }
    }

    private void ListenLoop(int generation)
    {
        UdpClient client = null;
        try
        {
            client = new UdpClient(new IPEndPoint(
                IPAddress.Parse(Constants.UdpListenHost), _port));
            client.Client.ReceiveTimeout = ReceiveTimeoutMs;

            lock (_sync)
            {
                if (generation != _generation) return;    // 已被新一轮 Start 取代
                _client = client;
            }

            while (_running)
            {
                try
                {
                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = client.Receive(ref remote);          // 阻塞，直到收到或超时
                    string message = Encoding.UTF8.GetString(data).Trim();
                    RaiseMessage(message);
                }
                catch (SocketException ex)
                {
                    if (!_running) break;                              // Stop() 关闭 socket → 正常退出
                    if (ex.SocketErrorCode == SocketError.TimedOut ||
                        ex.SocketErrorCode == SocketError.WouldBlock)
                        continue;                                      // 超时 → 再次检查运行标志
                    Log.Error($"UDP 监听错误: {ex.Message}");
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;                                             // Stop() 关掉了 socket
                }
            }
        }
        catch (Exception ex)
        {
            // _running=false 表示是主动停止，此时 WSAENOTSOCK(10038) 属于正常行为，不报错。
            if (_running)
                Log.Error("UDP 监听错误", ex);
            else
                Log.Debug($"UDP 监听已停止 (socket 正常关闭): {ex.Message}");
        }
        finally
        {
            try { client?.Dispose(); }
            catch (Exception) { /* 忽略 */ }

            lock (_sync)
            {
                // 只清理自己这一轮的状态，避免旧线程覆盖新一轮。
                if (generation == _generation)
                {
                    if (ReferenceEquals(_client, client)) _client = null;
                    _running = false;
                }
            }
        }
    }

    private void RaiseMessage(string message)
    {
        EventHandler<string> handler = MessageReceived;
        if (handler == null) return;

        try
        {
            handler(this, message);
        }
        catch (Exception ex)
        {
            // 订阅方异常不能打断接收线程
            Log.Error("UDP 消息处理异常", ex);
        }
    }
}

