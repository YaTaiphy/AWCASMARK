using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AWCSMARK.Core;

namespace AWCSMARK.Net;

/// <summary>
/// 网络通信：队友位置同步与服务器可达性检查（对应 Python 版 network/http_client.py）。
/// 协议不变：先 1.5s TCP 预检，再 POST /team，JSON 字段
/// teamcode / heading / x / y / z / timestamp / callSign / id。
/// </summary>
public static class HttpTeamClient
{
    /// <summary>TCP 预检超时（毫秒）。对应 settimeout(1.5)。</summary>
    private const int PrecheckTimeoutMs = 1500;

    /// <summary>POST /team 超时。对应 HTTPConnection(..., timeout=5)。</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private static readonly HttpClient Http = new() { Timeout = RequestTimeout };

    private static readonly JsonSerializerOptions TeamJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,      // 服务器给的是 callSign
    };

    /// <summary>TCP 连接检查（只判断端口是否可达）。对应 check_server_health。</summary>
    public static bool CheckServerHealth(string host, int port, double timeoutSeconds = 3.0)
    {
        int timeoutMs = (int)Math.Max(0.0, Math.Round(timeoutSeconds * 1000.0, MidpointRounding.AwayFromZero));
        try
        {
            using var client = new TcpClient();
            Task connect = client.ConnectAsync(host, port);
            if (connect.Wait(timeoutMs))
                return true;

            Log.Warn($"无法连接到服务器 {host}:{port} - 连接超时");
            return false;
        }
        catch (Exception ex)
        {
            Log.Warn($"无法连接到服务器 {host}:{port} - {Unwrap(ex).Message}");
            return false;
        }
    }

    /// <summary>
    /// 上报本机位置并获取队友列表。对应 sync_team_data。
    /// 返回 (status, team)：已剔除 id == ProgramId 的自己；失败时 team 为 null。
    /// </summary>
    public static (int Status, List<TeamMember> Team) SyncTeamData(
        OwnShipData plane, string serverIp, int serverPort, AppConfig config)
    {
        config ??= AppConfig.Instance;
        if (plane == null)
        {
            // 没有本机数据（UDP 还没来）时不做请求，等价于 Python 里取 plane_data 键失败的路径。
            return (-1, null);
        }

        // 快速 TCP 预检：1.5 秒内连不上就直接放弃，避免阻塞卡顿。
        if (!PrewarmConnect(serverIp, serverPort))
            return (-1, null);

        try
        {
            string callSign = string.IsNullOrEmpty(config.CallSign.Text)
                ? config.CallSign.Num ?? ""
                : config.CallSign.Text.Substring(0, 1) + (config.CallSign.Num ?? "");

            var payload = new JsonObject
            {
                ["teamcode"] = config.TeamCode ?? "",
                ["heading"] = plane.Heading,
                ["x"] = plane.X,
                ["y"] = plane.Y,
                ["z"] = plane.Z,
                ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),   // int(time.time())
                ["callSign"] = callSign,
                ["id"] = config.ProgramId,
            };
            string json = payload.ToJsonString();

            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"http://{serverIp}:{serverPort}/team")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };

            using var cts = new CancellationTokenSource(RequestTimeout);
            using HttpResponseMessage response = Http.Send(request, cts.Token);

            int status = (int)response.StatusCode;
            if (status != 200)
            {
                Log.Warn($"队友同步失败，状态码: {status}");
                return (status, null);
            }

            string text = response.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult();
            List<TeamMember> mates = JsonSerializer.Deserialize<List<TeamMember>>(text, TeamJsonOptions);

            var team = new List<TeamMember>();
            if (mates != null)
            {
                foreach (TeamMember mate in mates)
                {
                    // 去除自身
                    if (mate != null && mate.Id != config.ProgramId)
                        team.Add(mate);
                }
            }

            return (200, team);
        }
        catch (Exception ex)
        {
            Log.Error("队友同步错误", Unwrap(ex));
            return (-1, null);
        }
    }

    /// <summary>1.5s 内的空连接预检；失败返回 false（不抛异常）。</summary>
    private static bool PrewarmConnect(string host, int port)
    {
        try
        {
            using var probe = new TcpClient();
            Task connect = probe.ConnectAsync(host, port);
            return connect.Wait(PrecheckTimeoutMs);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static Exception Unwrap(Exception ex) =>
        ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;
}
