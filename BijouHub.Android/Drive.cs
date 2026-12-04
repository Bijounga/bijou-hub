using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BijouHub.Services;

namespace BijouHub.Droid;

// The few Drive calls the phone needs, all inside the BijouHub folder: read its files, and add to
// and read the phone-inbox. It never writes or deletes anything else.
public class Drive(string token, string folderName)
{
    private const string Files = "https://www.googleapis.com/drive/v3/files";
    private const string FolderType = "application/vnd.google-apps.folder";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private string? _folder;
    private string? _inbox;

    private async Task<string> SendAsync(HttpRequestMessage request)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await Http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Drive said {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
        return body;
    }

    private Task<string> GetAsync(string url) => SendAsync(new HttpRequestMessage(HttpMethod.Get, url));

    // Matches newest first.
    private async Task<List<string>> FindAsync(string query)
    {
        var url = $"{Files}?q={WebUtility.UrlEncode(query + " and trashed=false")}&orderBy=modifiedTime%20desc&pageSize=200&fields=files(id)";
        using var doc = JsonDocument.Parse(await GetAsync(url));
        return doc.RootElement.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("id").GetString()!).ToList();
    }

    private Task<string> DownloadAsync(string id) => GetAsync($"{Files}/{id}?alt=media");

    private async Task<string> FolderAsync()
    {
        if (_folder != null) return _folder;
        var named = $"name='{folderName}' and mimeType='{FolderType}'";
        var found = await FindAsync(named + " and 'root' in parents");
        if (found.Count == 0) found = await FindAsync(named);
        return _folder = found.FirstOrDefault()
            ?? throw new InvalidOperationException($"There's no \"{folderName}\" folder in this Google account's Drive.");
    }

    private async Task<string?> InboxAsync(bool create)
    {
        if (_inbox != null) return _inbox;
        var parent = await FolderAsync();
        var found = await FindAsync($"name='{PhoneInbox.FolderName}' and mimeType='{FolderType}' and '{parent}' in parents");
        if (found.Count > 0) return _inbox = found[0];
        if (!create) return null;

        var request = new HttpRequestMessage(HttpMethod.Post, Files)
        {
            Content = Json(new { name = PhoneInbox.FolderName, mimeType = FolderType, parents = new[] { parent } })
        };
        using var doc = JsonDocument.Parse(await SendAsync(request));
        return _inbox = doc.RootElement.GetProperty("id").GetString();
    }

    private static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    // A file in the BijouHub folder that may not exist yet (the notepad, the channels).
    public async Task<string?> ReadOptionalAsync(string name)
    {
        var found = await FindAsync($"name='{name}' and '{await FolderAsync()}' in parents");
        return found.Count == 0 ? null : await DownloadAsync(found[0]);
    }

    public async Task<string> ReadProjectsAsync()
    {
        var found = await FindAsync($"name='projects.json' and '{await FolderAsync()}' in parents");
        if (found.Count == 0) throw new InvalidOperationException($"There's no projects.json in the \"{folderName}\" folder yet.");
        return await DownloadAsync(found[0]);
    }

    // Changes sent but not yet folded in by a computer.
    public async Task<List<PhoneChange>> ReadInboxAsync()
    {
        var changes = new List<PhoneChange>();
        if (await InboxAsync(create: false) is not { } inbox) return changes;
        foreach (var id in await FindAsync($"'{inbox}' in parents"))
        {
            try
            {
                if (JsonSerializer.Deserialize<PhoneChange>(await DownloadAsync(id)) is { } change) changes.Add(change);
            }
            catch (Exception e) when (e is JsonException or HttpRequestException { StatusCode: HttpStatusCode.NotFound })
            {
                // taken in by a computer a moment ago, or not a change
            }
        }
        return changes;
    }

    public async Task SendAsync(PhoneChange change)
    {
        var inbox = await InboxAsync(create: true);
        var content = new MultipartContent("related")
        {
            Json(new { name = change.Id + "-" + change.When.Ticks + ".json", parents = new[] { inbox } }),
            Json(change)
        };
        await SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart")
        {
            Content = content
        });
    }
}
