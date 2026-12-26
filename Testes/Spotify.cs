using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using DynamicIsland.Services;

static partial class Program
{
    /// <summary>Um Spotify de mentira: nada sai do PC e nenhuma música de verdade é tocada.</summary>
    class FakeSpotify : HttpMessageHandler
    {
        public readonly List<string> Calls = new();
        public string Devices = "", LastBody = "";
        public bool Premium = true, KnowsIsrc = true, Revoked;
        public int Expired;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancel);
            string url = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            Calls.Add($"{request.Method} {url} {body}");
            HttpResponseMessage Answer(string json, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(json) };
            if (url == "/api/token")
                return Revoked ? Answer("{\"error\":\"invalid_grant\"}", HttpStatusCode.BadRequest)
                    : Answer("{\"access_token\":\"t\",\"expires_in\":3600" + (body.Contains("authorization_code") ? ",\"refresh_token\":\"chave-secreta\"" : "") + "}");
            if (Expired-- > 0) return Answer("{}", HttpStatusCode.Unauthorized);
            if (url.StartsWith("/v1/search"))
                return Answer(url.Contains("isrc:") && !KnowsIsrc ? "{\"tracks\":{\"items\":[]}}" : "{\"tracks\":{\"items\":[{\"uri\":\"spotify:track:1\",\"album\":{\"uri\":\"spotify:album:2\"}}]}}");
            if (url.StartsWith("/v1/me/player/devices")) return Answer("{\"devices\":[" + Devices + "]}");
            LastBody = body;
            return Premium ? new(HttpStatusCode.NoContent) : Answer("{\"error\":{\"reason\":\"PREMIUM_REQUIRED\"}}", HttpStatusCode.Forbidden);
        }
    }

    static async Task Spotify()
    {
        string file = Path.Combine(Environment.GetEnvironmentVariable("DYNAMICISLAND_DATA") ?? throw new InvalidOperationException("Sem perfil de teste"), "spotify.dat");
        File.Delete(file);
        string Device(string id, string name, string type, bool active) => $"{{\"id\":\"{id}\",\"name\":\"{name}\",\"type\":\"{type}\",\"is_active\":{(active ? "true" : "false")},\"is_restricted\":false}}";
        string pc = Device("pc", Environment.MachineName, "Computer", false), phone = Device("cel", "Celular", "Smartphone", false);
        var fake = new FakeSpotify { Devices = phone + "," + pc };
        var spotify = new SpotifyService(fake);
        int opened = 0;
        Task<bool> Play() => spotify.PlayAsync("Música", "Banda", "BR123", () => { opened++; fake.Devices = pc; });
        Check("spotify: sem login não tenta tocar", !await Play() && fake.Calls.Count == 0);

        using var browser = new HttpClient();
        string authorize = "";
        void Browser(string address, bool accept) => Task.Run(async () =>
        {
            authorize = address;
            var q = new Uri(address).Query[1..].Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
            await browser.GetAsync(q["redirect_uri"] + "?code=falso&state=outro"); // outra página tentando se passar pelo Spotify
            await browser.GetAsync(q["redirect_uri"] + (accept ? "?code=certo" : "?error=access_denied") + "&state=" + q["state"]);
        });
        Check("spotify: recusar no navegador", await spotify.ConnectAsync("id", a => Browser(a, false)) != null && !spotify.IsConnected);
        Check("spotify: login", await spotify.ConnectAsync("id", a => Browser(a, true)) == null && spotify.IsConnected);
        Check("spotify: login usa PKCE e ignora resposta de estranhos", authorize.Contains("code_challenge_method=S256") && fake.Calls.Single(c => c.Contains("/api/token")) is var t && t.Contains("code=certo") && t.Contains("code_verifier="));
        Check("spotify: chave guardada cifrada", File.Exists(file) && !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("chave-secreta"));

        Check("spotify: toca neste PC, não no celular parado", await Play() && fake.Calls[^1].StartsWith("PUT /v1/me/player/play?device_id=pc") && opened == 0, fake.Calls[^1]);
        Check("spotify: começa na música e segue o álbum", fake.LastBody.Contains("spotify:album:2") && fake.LastBody.Contains("spotify:track:1"), fake.LastBody);
        fake.Devices = pc + "," + Device("cel", "Celular", "Smartphone", true);
        Check("spotify: usa o aparelho que já está tocando", await Play() && fake.Calls[^1].Contains("device_id=cel"));
        fake.KnowsIsrc = false; Check("spotify: sem o código da gravação busca pelo nome", await Play() && fake.Calls.Any(c => c.Contains("track:Música artist:Banda")));
        spotify = new SpotifyService(fake); fake.Expired = 1;
        Check("spotify: continua conectado ao reabrir e renova o acesso", spotify.IsConnected && await Play());
        fake.Devices = ""; Check("spotify: fechado, abre e toca", await Play() && opened == 1);
        fake.Premium = false; Check("spotify: sem Premium cai para abrir o app", !await Play() && spotify.IsConnected);
        fake.Revoked = true; fake.Expired = 1; Check("spotify: permissão removida desconecta", !await Play() && !spotify.IsConnected && !File.Exists(file));
    }
}
