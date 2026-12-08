using System.Net.Http;
public class CallsOut { public string Get() { using (var c = new HttpClient()) return c.GetStringAsync("https://example.com").Result; } }
