using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Json;

namespace MailInsights.Tests.Support;

/// <summary>
/// In-memory stand-in for gmail.googleapis.com and oauth2.googleapis.com at the HTTP level: users.messages.list (with
/// paging), users.messages.get, batch requests, users.getProfile, the token endpoint (code exchange and refresh) and
/// revoke. Lets tests drive the real Google client and our OAuth code with no network and no real account.
/// </summary>
internal sealed partial class FakeGmailServer : HttpMessageHandler
{
    public const string AccessToken = "fake-access-token-not-real";
    public const string RefreshToken = "fake-refresh-token-not-real";

    private readonly object _gate = new();

    public List<Message> Messages { get; } = [];

    /// <summary>Ids per list page (Gmail uses up to 500).</summary>
    public int ListPageSize { get; set; } = 500;

    public string ProfileAddress { get; set; } = "someone.test@gmail.com";

    /// <summary>Every q sent to users.messages.list.</summary>
    public List<string> Queries { get; } = [];

    /// <summary>"METHOD operation" for every outer request (list, get, batch, profile, token, revoke).</summary>
    public List<string> Log { get; } = [];

    /// <summary>Ids per batch request, in order.</summary>
    public List<IReadOnlyList<string>> Batches { get; } = [];

    /// <summary>Statuses to answer list calls with before answering normally (e.g. 429, 429).</summary>
    public Queue<HttpStatusCode> ListFailures { get; } = new();

    /// <summary>Id to the number of times its batch item answers 429 before succeeding.</summary>
    public Dictionary<string, int> ItemRateLimits { get; } = new(StringComparer.Ordinal);

    /// <summary>Every Gmail call answers 401 (the access token was revoked).</summary>
    public bool Unauthorized { get; set; }

    /// <summary>Scope string returned by the token endpoint for a code exchange.</summary>
    public string GrantedScope { get; set; } = "https://www.googleapis.com/auth/gmail.readonly";

    /// <summary>Refresh answers 400 invalid_grant (the refresh token expired or was revoked).</summary>
    public bool RefreshFails { get; set; }

    /// <summary>When set, refresh answers 401 with this OAuth error (e.g. invalid_client: wrong client secret).</summary>
    public string? RefreshError { get; set; }

    /// <summary>When set, the code exchange answers 400 with this OAuth error code (e.g. invalid_client).</summary>
    public string? ExchangeError { get; set; }

    /// <summary>Raw form bodies sent to the token endpoint.</summary>
    public List<string> TokenRequests { get; } = [];

    public List<string> RevokedTokens { get; } = [];

    /// <summary>The revoke endpoint never answers (until the caller gives up).</summary>
    public bool RevokeHangs { get; set; }

    /// <summary>Called when a revoke request arrives (e.g. to cancel the caller's request at that exact moment).</summary>
    public Action? OnRevoke { get; set; }

    /// <summary>Every request's method and full URL (for read-only checks).</summary>
    public List<string> Requests { get; } = [];

    /// <summary>The bodies of batch requests (to check the inner methods).</summary>
    public List<string> BatchBodies { get; } = [];

    public void Add(Message message) => Messages.Add(message);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_gate)
        {
            Requests.Add($"{request.Method} {uri}");
        }

        if (uri.Host == "oauth2.googleapis.com")
        {
            if (uri.AbsolutePath == "/revoke")
            {
                OnRevoke?.Invoke();
            }

            if (RevokeHangs && uri.AbsolutePath == "/revoke")
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return OAuth(request, uri, body);
        }

        if (uri.Host != "gmail.googleapis.com")
        {
            throw new InvalidOperationException("FakeGmailServer: unexpected host " + uri.Host);
        }

        if (Unauthorized)
        {
            Record("401 " + uri.AbsolutePath);
            return Json(HttpStatusCode.Unauthorized, Error(401, "UNAUTHENTICATED", "authError"));
        }

        if (request.Method == HttpMethod.Post && uri.AbsolutePath is "/batch" or "/batch/gmail/v1")
        {
            Record("POST batch");
            return Batch(body, request.Content!.Headers.ContentType!.Parameters.First(p => p.Name == "boundary").Value!.Trim('"'));
        }

        if (request.Method != HttpMethod.Get)
        {
            throw new InvalidOperationException($"FakeGmailServer: {request.Method} {uri} is not a read.");
        }

        return Get(uri);
    }

    private HttpResponseMessage Get(Uri uri)
    {
        var path = uri.AbsolutePath;
        if (path == "/gmail/v1/users/me/profile")
        {
            Record("GET profile");
            return Json(HttpStatusCode.OK, Serialize(new Profile { EmailAddress = ProfileAddress }));
        }

        if (path == "/gmail/v1/users/me/messages")
        {
            Record("GET list");
            lock (_gate)
            {
                if (ListFailures.TryDequeue(out var failure))
                {
                    return Json(failure, Error((int)failure, "RESOURCE_EXHAUSTED", "rateLimitExceeded"));
                }
            }

            return List(uri);
        }

        if (path.StartsWith("/gmail/v1/users/me/messages/", StringComparison.Ordinal))
        {
            Record("GET message");
            var (status, json) = Message(uri);
            return Json(status, json);
        }

        throw new InvalidOperationException("FakeGmailServer: unexpected path " + path);
    }

    private HttpResponseMessage List(Uri uri)
    {
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var q = query["q"] ?? string.Empty;
        lock (_gate)
        {
            Queries.Add(q);
        }

        var after = AfterRegex().Match(q) is { Success: true } m ? long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 1000 : long.MinValue;
        var all = Messages
            .Where(x => (x.InternalDate ?? 0) > after)
            .OrderByDescending(x => x.InternalDate)
            .Select(x => x.Id)
            .ToList();
        var start = int.TryParse(query["pageToken"], out var token) ? token : 0;
        var page = all.Skip(start).Take(ListPageSize).ToList();
        var next = start + page.Count < all.Count ? (start + page.Count).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        var response = new ListMessagesResponse
        {
            Messages = page.Select(id => new Message { Id = id }).ToList(),
            NextPageToken = next,
            ResultSizeEstimate = all.Count,
        };
        return Json(HttpStatusCode.OK, Serialize(response));
    }

    private (HttpStatusCode Status, string Json) Message(Uri uri)
    {
        var id = Uri.UnescapeDataString(uri.AbsolutePath["/gmail/v1/users/me/messages/".Length..]);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        lock (_gate)
        {
            if (ItemRateLimits.TryGetValue(id, out var left) && left > 0)
            {
                ItemRateLimits[id] = left - 1;
                return (HttpStatusCode.TooManyRequests, Error(429, "RESOURCE_EXHAUSTED", "rateLimitExceeded"));
            }
        }

        var message = Messages.FirstOrDefault(x => x.Id == id);
        if (message is null)
        {
            return (HttpStatusCode.NotFound, Error(404, "NOT_FOUND", "notFound"));
        }

        if (string.Equals(query["format"], "metadata", StringComparison.OrdinalIgnoreCase))
        {
            var wanted = query.GetValues("metadataHeaders") ?? [];
            message = new Message
            {
                Id = message.Id,
                InternalDate = message.InternalDate,
                Snippet = message.Snippet,
                Payload = new MessagePart
                {
                    MimeType = message.Payload?.MimeType,
                    Headers = (message.Payload?.Headers ?? []).Where(h => wanted.Contains(h.Name, StringComparer.OrdinalIgnoreCase)).ToList(),
                },
            };
        }

        return (HttpStatusCode.OK, Serialize(message));
    }

    private HttpResponseMessage Batch(string body, string boundary)
    {
        var urls = InnerRequestRegex().Matches(body).Select(m => (Method: m.Groups[1].Value, Url: m.Groups[2].Value)).ToList();
        lock (_gate)
        {
            BatchBodies.Add(body);
            Batches.Add(urls.Select(u => Uri.UnescapeDataString(new Uri(u.Url).AbsolutePath.Split('/')[^1])).ToList());
        }

        var reply = new StringBuilder();
        const string replyBoundary = "batch_fake_reply";
        foreach (var (method, url) in urls)
        {
            if (method != "GET")
            {
                throw new InvalidOperationException($"FakeGmailServer: batch item {method} is not a read.");
            }

            var (status, json) = Message(new Uri(url));
            reply.Append("--").Append(replyBoundary).Append("\r\n")
                .Append("Content-Type: application/http\r\n\r\n")
                .Append("HTTP/1.1 ").Append((int)status).Append(' ').Append(status).Append("\r\n")
                .Append("Content-Type: application/json; charset=UTF-8\r\n\r\n")
                .Append(json).Append("\r\n");
        }

        reply.Append("--").Append(replyBoundary).Append("--\r\n");
        _ = boundary;
        var content = new StringContent(reply.ToString(), Encoding.UTF8);
        content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse($"multipart/mixed; boundary={replyBoundary}");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private HttpResponseMessage OAuth(HttpRequestMessage request, Uri uri, string body)
    {
        if (uri.AbsolutePath == "/revoke")
        {
            Record("POST revoke");
            var form = System.Web.HttpUtility.ParseQueryString(body.Length > 0 ? body : uri.Query.TrimStart('?'));
            lock (_gate)
            {
                RevokedTokens.Add(form["token"] ?? string.Empty);
            }

            return Json(HttpStatusCode.OK, "{}");
        }

        if (uri.AbsolutePath != "/token" || request.Method != HttpMethod.Post)
        {
            throw new InvalidOperationException("FakeGmailServer: unexpected OAuth call " + uri);
        }

        var fields = System.Web.HttpUtility.ParseQueryString(body);
        lock (_gate)
        {
            TokenRequests.Add(body);
        }

        if (fields["grant_type"] == "refresh_token")
        {
            Record("POST token refresh");
            if (RefreshError is { } refreshError)
            {
                return Json(HttpStatusCode.Unauthorized, $$"""{"error":"{{refreshError}}","error_description":"fake"}""");
            }

            return RefreshFails
                ? Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""")
                : Json(HttpStatusCode.OK, $$"""{"access_token":"{{AccessToken}}","expires_in":3599,"scope":"{{GrantedScope}}","token_type":"Bearer"}""");
        }

        Record("POST token exchange");
        if (ExchangeError is { } error)
        {
            return Json(HttpStatusCode.BadRequest, $$"""{"error":"{{error}}","error_description":"fake"}""");
        }

        return Json(
            HttpStatusCode.OK,
            $$"""{"access_token":"{{AccessToken}}","expires_in":3599,"refresh_token":"{{RefreshToken}}","scope":"{{GrantedScope}}","token_type":"Bearer"}""");
    }

    private void Record(string entry)
    {
        lock (_gate)
        {
            Log.Add(entry);
        }
    }

    private static string Serialize(object value) => NewtonsoftJsonSerializer.Instance.Serialize(value);

    private static string Error(int code, string status, string reason) =>
        $$$"""{"error":{"code":{{{code}}},"message":"fake error","status":"{{{status}}}","errors":[{"message":"fake error","domain":"usageLimits","reason":"{{{reason}}}"}]}}""";

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [GeneratedRegex(@"after:(-?\d+)")]
    private static partial Regex AfterRegex();

    [GeneratedRegex(@"^(GET|POST|PUT|PATCH|DELETE) (https://\S+)", RegexOptions.Multiline)]
    private static partial Regex InnerRequestRegex();
}

/// <summary>Builds Gmail API messages (format=full) for tests.</summary>
internal static class GmailFixtures
{
    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Base64Url(string text, System.Text.Encoding? encoding = null) => Base64Url((encoding ?? System.Text.Encoding.UTF8).GetBytes(text));

    public static MessagePartHeader H(string name, string value) => new() { Name = name, Value = value };

    public static MessagePart Text(string mime, string text, string charset = "UTF-8", System.Text.Encoding? encoding = null) => new()
    {
        MimeType = mime,
        Filename = string.Empty,
        Headers = [H("Content-Type", $"{mime}; charset=\"{charset}\"")],
        Body = new MessagePartBody { Data = Base64Url(text, encoding), Size = text.Length },
    };

    public static MessagePart Attachment(string fileName, string mime = "application/pdf") => new()
    {
        MimeType = mime,
        Filename = fileName,
        Headers = [H("Content-Type", $"{mime}; name=\"{fileName}\""), H("Content-Disposition", $"attachment; filename=\"{fileName}\"")],
        Body = new MessagePartBody { AttachmentId = "att-" + fileName, Size = 1234 },
    };

    public static MessagePart Multipart(string subtype, params MessagePart[] parts) => new()
    {
        MimeType = "multipart/" + subtype,
        Filename = string.Empty,
        Headers = [H("Content-Type", $"multipart/{subtype}; boundary=\"b-{subtype}\"")],
        Body = new MessagePartBody { Size = 0 },
        Parts = parts,
    };

    public static Message Message(
        string id,
        DateTimeOffset receivedAt,
        MessagePart? body = null,
        string subject = "Subject",
        string from = "Shop <orders@shop.example>",
        string to = "Me <me@correo.example>",
        string snippet = "Snippet text")
    {
        var payload = body ?? Text("text/plain", "Hello " + id);
        payload.Headers = [H("From", from), H("To", to), H("Subject", subject), .. payload.Headers ?? []];
        return new Message
        {
            Id = id,
            ThreadId = "t-" + id,
            InternalDate = receivedAt.ToUnixTimeMilliseconds(),
            Snippet = snippet,
            LabelIds = ["INBOX"],
            Payload = payload,
        };
    }
}
