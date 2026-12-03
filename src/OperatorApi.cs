using System;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace FulcrumSimTools
{
    /// <summary>Drives the app through its own control API, the same one the puck page uses.</summary>
    internal static class OperatorApi
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

        public static string BaseUrl =>
            Environment.GetEnvironmentVariable("SIM_TOOLS_API") ?? "http://127.0.0.1:9004";

        public static string LastResult { get; private set; } = string.Empty;

        public static void Send(string actionId) =>
            Post("/api/action", "{\"actionId\":\"" + actionId + "\",\"payload\":{}}", actionId);

        /// <summary>A POST to another of the page's routes, e.g. /api/call/mute.</summary>
        public static void Post(string path, string json = "{}", string? name = null)
        {
            name ??= path;
            LastResult = name + " ...";
            _ = Task.Run(async () =>
            {
                string line;
                try
                {
                    var body = new StringContent(json, Encoding.UTF8, "application/json");
                    using HttpResponseMessage resp = await Http.PostAsync(BaseUrl + path, body).ConfigureAwait(false);
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    line = $"{name} -> {(int)resp.StatusCode} {Trim(text)}";
                }
                catch (Exception ex)
                {
                    line = $"{name} -> {ex.GetType().Name}: {ex.Message}";
                }
                LastResult = line;
                SimToolsBootstrap.Log("action " + line);
            });
        }

        private static string Trim(string s) => s.Length > 160 ? s.Substring(0, 160) + "..." : s;
    }
}
