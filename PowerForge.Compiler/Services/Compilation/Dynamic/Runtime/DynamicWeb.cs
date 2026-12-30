#nullable enable
using System.Collections;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge.Generated.Dynamic;

/// <summary>What Invoke-WebRequest returns.</summary>
internal sealed class PsWebResponse
{
    public int StatusCode { get; init; }
    public string StatusDescription { get; init; } = "";
    /// <summary>Text, or bytes for pictures and other files.</summary>
    public object Content { get; init; } = "";
    public string RawContent { get; init; } = "";
    public Hashtable Headers { get; init; } = new();
    public object?[] Images => Tags("img", closed: false);
    public object?[] InputFields => Tags("input", closed: false);
    public object?[] Links => Tags("a", closed: true);
    public long RawContentLength { get; init; }
    public Hashtable RelationLink { get; } = new();
    internal HttpResponseMessage Message { get; init; } = null!;
    public HttpResponseMessage GetBaseResponse() => Message;

    private object?[] Tags(string tag, bool closed) => Content is not string text ? System.Array.Empty<object?>()
        : Regex.Matches(text, closed ? $@"<{tag}\s[^>]*?(/>|>.*?</{tag}>)" : $@"<{tag}\s[^>]*?>", RegexOptions.IgnoreCase | RegexOptions.Singleline).Select(match =>
        {
            var result = (PSCustomObject)Ps.Object("outerHTML", match.Value, "tagName", tag.ToUpperInvariant());
            foreach (Match item in Regex.Matches(match.Value[..(match.Value.IndexOf('>') + 1)], @"\s([\w-]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))")) result[item.Groups[1].Value] = WebUtility.HtmlDecode(item.Groups[2].Value + item.Groups[3].Value + item.Groups[4].Value);
            return (object?)result;
        }).ToArray();
}

/// <summary>Cookies and settings that several requests share.</summary>
internal sealed class WebRequestSession
{
    public CookieContainer Cookies { get; set; } = new();
    public Hashtable Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ICredentials? Credentials { get; set; }
    public string? UserAgent { get; set; }
    public bool UseDefaultCredentials { get; set; }
    public int MaximumRedirection { get; set; } = -1;
    /// <summary>The password or token in this session came with an encrypted connection and should stay on one.</summary>
    internal bool Guarded { get; set; }
}

/// <summary>The server answered with an error.</summary>
internal sealed class HttpResponseException(string message, HttpResponseMessage response) : HttpRequestException(message, null, response.StatusCode)
{
    public HttpResponseMessage Response { get; } = response;
}

internal sealed partial class CommandStage
{
    /// <summary>Invoke-WebRequest and Invoke-RestMethod.</summary>
    private void Request(object? piped, bool rest)
    {
        var address = Ps.Str(this["Uri"]);
        if (address.Length == 0) throw new RuntimeException("Cannot bind argument to parameter 'Uri' because it is null.");
        if (!address.Contains("://", StringComparison.Ordinal)) address = "http://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var target)) throw new RuntimeException($"Invalid URI: {address}");
        if (target.Scheme is not ("http" or "https")) throw new RuntimeException($"The '{target.Scheme}' scheme is not supported.");
        var method = Has("CustomMethod") ? Ps.Str(this["CustomMethod"]).ToUpperInvariant() : Has("Method") ? Ps.Str(this["Method"]).ToUpperInvariant() : "GET";
        if (method == "DEFAULT") method = "GET";
        var body = Has("Body") ? this["Body"] : _fromPipeline && HasInput ? piped : null;
        var session = this["WebSession"] as WebRequestSession ?? new WebRequestSession();

        if (body is IDictionary query && method is "GET") { target = new UriBuilder(target) { Query = string.Join("&", new[] { target.Query.TrimStart('?'), Form(query) }.Where(static part => part.Length > 0)) }.Uri; body = null; }

        using var handler = new SocketsHttpHandler { CookieContainer = session.Cookies, AutomaticDecompression = DecompressionMethods.All };
        var redirects = Has("MaximumRedirection") ? Number("MaximumRedirection") : session.MaximumRedirection;
        if (redirects == 0) handler.AllowAutoRedirect = false; else if (redirects > 0) handler.MaxAutomaticRedirections = redirects;
        if (On("SkipCertificateCheck")) handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
        if (On("NoProxy")) handler.UseProxy = false;
        else if (Has("Proxy")) handler.Proxy = new WebProxy(Ps.Str(this["Proxy"])) { Credentials = On("ProxyUseDefaultCredentials") ? CredentialCache.DefaultCredentials : (this["ProxyCredential"] as PSCredential)?.GetNetworkCredential() };
        var (authorization, credentials) = Authorize(target);
        if (session.Guarded && authorization is null && credentials is null && target.Scheme != "https" && !On("AllowUnencryptedAuthentication")) throw Unencrypted();
        if (On("UseDefaultCredentials") || session.UseDefaultCredentials) handler.Credentials = CredentialCache.DefaultCredentials;
        else handler.Credentials = credentials ?? session.Credentials;
        if (Has("SessionVariable"))
        {
            session.Credentials = credentials;
            session.UseDefaultCredentials = On("UseDefaultCredentials");
            session.Guarded = (authorization is not null || credentials is not null) && target.Scheme == "https" && !On("AllowUnencryptedAuthentication");
            if (authorization is not null) session.Headers["Authorization"] = authorization;
            if (Has("UserAgent")) session.UserAgent = Ps.Str(this["UserAgent"]);
            if (this["Headers"] is IDictionary kept) foreach (DictionaryEntry item in kept) session.Headers[item.Key] = item.Value;
            scope.Cell(Ps.Str(this["SessionVariable"])).Set(session);
        }

        var limit = Has("TimeoutSec") ? Number("TimeoutSec") : 0;
        using var client = new HttpClient(handler) { Timeout = limit > 0 ? TimeSpan.FromSeconds(limit) : System.Threading.Timeout.InfiniteTimeSpan };
        var retries = Has("MaximumRetryCount") ? Number("MaximumRetryCount") : 0;
        HttpResponseMessage response;
        while (true)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), target) { Content = Load(body, method, session) };
            request.Headers.TryAddWithoutValidation("User-Agent", Has("UserAgent") ? Ps.Str(this["UserAgent"]) : session.UserAgent ?? $"Mozilla/5.0 ({System.Runtime.InteropServices.RuntimeInformation.OSDescription}; {System.Globalization.CultureInfo.CurrentCulture.Name}) PowerShell/7.6");
            if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
            if (On("DisableKeepAlive")) request.Headers.ConnectionClose = true;
            foreach (var headers in new[] { session.Headers, this["Headers"] as IDictionary })
                if (headers is not null) foreach (DictionaryEntry item in headers)
                    if (!(Has("ContentType") && Ps.Str(item.Key).Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) && !(headers == session.Headers && authorization is not null && Ps.Str(item.Key).Equals("Authorization", StringComparison.OrdinalIgnoreCase))) Head(request, Ps.Str(item.Key), Ps.Str(item.Value));
            try { response = client.Send(request, HttpCompletionOption.ResponseHeadersRead); }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            {
                Refuse(error, error is HttpRequestException ? error.InnerException?.Message : null);
                return;
            }
            if (retries-- <= 0 || (int)response.StatusCode is not (304 or >= 400 and <= 599)) break;
            // A server that is busy says when to come back.
            var wait = (int)response.StatusCode == 429 && response.Headers.RetryAfter is { } later ? later.Delta ?? later.Date - DateTimeOffset.UtcNow : null;
            response.Dispose();
            System.Threading.Thread.Sleep(wait is { } asked && asked > TimeSpan.Zero && asked.TotalMilliseconds < int.MaxValue ? asked : TimeSpan.FromSeconds(Has("RetryIntervalSec") ? Number("RetryIntervalSec") : 5));
        }

        try { Receive(response, rest); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException) { Refuse(error, null); }
    }

    private void Receive(HttpResponseMessage response, bool rest)
    {
        if (!response.IsSuccessStatusCode && !On("SkipHttpErrorCheck"))
        {
            var text = Text(response, Bytes(response));
            var kind = response.Content.Headers.ContentType?.MediaType ?? "";
            if (IsJson(kind)) { try { text = Environment.NewLine + System.Text.Json.Nodes.JsonNode.Parse(text)!.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() }); } catch (Exception error) when (error is System.Text.Json.JsonException or NullReferenceException) { } }
            else text = Regex.Replace(text, "<[^>]*>", "");
            Refuse(new HttpResponseException($"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).", response), text);
            return;
        }
        if (Has("StatusCodeVariable")) scope.Cell(Ps.Str(this["StatusCodeVariable"])).Set((int)response.StatusCode);
        if (Has("ResponseHeadersVariable")) scope.Cell(Ps.Str(this["ResponseHeadersVariable"])).Set(Headers(response));
        string? file = null;
        if (Has("OutFile"))
        {
            file = Full(Ps.Str(this["OutFile"]));
            if (Directory.Exists(file)) file = Path.Combine(file, Path.GetFileName(response.RequestMessage!.RequestUri!.LocalPath));
            using (var output = File.Create(file)) using (var input = response.Content.ReadAsStream()) input.CopyTo(output);
            if (!On("PassThru")) return;
        }
        var bytes = file is not null ? File.ReadAllBytes(file) : Bytes(response);
        var type = response.Content.Headers.ContentType?.MediaType ?? "";
        if (rest)
        {
            var text = Text(response, bytes);
            // JSON can be null, which is not the same as text that is no JSON.
            object? json;
            if (IsJson(type)) Next.Write(IsJsonText(text, out json) ? json : AsXml(text) ?? text);
            else Next.Write(AsXml(text) ?? (IsJsonText(text, out json) ? json : text));
            return;
        }
        var headers = Headers(response);
        var raw = new StringBuilder($"HTTP/{response.Version} {(int)response.StatusCode} {response.ReasonPhrase}\r\n");
        foreach (var item in response.Headers.Concat(response.Content.Headers)) raw.Append(item.Key).Append(": ").Append(string.Join(", ", item.Value)).Append("\r\n");
        var content = type.Length == 0 || type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || IsJson(type) || IsXml(type) || type.Contains("javascript", StringComparison.OrdinalIgnoreCase) || type.EndsWith("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)
            ? Text(response, bytes) : (object)bytes;
        Next.Write(new PsWebResponse
        {
            StatusCode = (int)response.StatusCode, StatusDescription = response.ReasonPhrase ?? "", Content = content, Headers = headers, RawContentLength = bytes.Length, Message = response,
            RawContent = raw.Append("\r\n").Append(content is string shown ? shown : Encoding.Latin1.GetString(bytes)).ToString()
        });
    }

    private static bool IsJsonText(string text, out object? value) { try { value = PowerForge.Generated.Dynamic.Json.Read(text, false, 1024); return true; } catch (RuntimeException) { value = null; return false; } }
    private static object? AsXml(string text) { if (!text.TrimStart().StartsWith('<')) return null; try { return XmlNodes.Parse(text); } catch (FormatException) { return null; } }
    private static bool IsJson(string type) => type.EndsWith("/json", StringComparison.OrdinalIgnoreCase) || type.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    private static bool IsXml(string type) => type.EndsWith("/xml", StringComparison.OrdinalIgnoreCase) || type.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);

    private static byte[] Bytes(HttpResponseMessage response)
    {
        using var input = response.Content.ReadAsStream();
        using var copy = new MemoryStream();
        input.CopyTo(copy);
        return copy.ToArray();
    }

    private static string Text(HttpResponseMessage response, byte[] bytes)
    {
        var encoding = Encoding.UTF8;
        try { if (response.Content.Headers.ContentType?.CharSet is { Length: > 0 } name) encoding = Encoding.GetEncoding(name.Trim('"')); }
        catch (ArgumentException) { }
        using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static Hashtable Headers(HttpResponseMessage response)
    {
        var result = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (var item in response.Headers.Concat(response.Content.Headers)) result[item.Key] = item.Value.ToArray();
        return result;
    }

    private static string Form(IDictionary values) => string.Join("&", Ps.Pairs(values).Select(static item => $"{WebUtility.UrlEncode(Ps.Str(item.Key))}={WebUtility.UrlEncode(Ps.Str(item.Value))}"));

    private HttpContent? Load(object? body, string method, WebRequestSession session)
    {
        // The headers of the request win over those the session keeps.
        var given = new[] { this["Headers"] as IDictionary, session.Headers }.Where(static headers => headers is not null).SelectMany(static headers => Ps.Pairs(headers!)).Where(static item => Ps.Str(item.Key).Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Select(static item => Ps.Str(item.Value)).ToArray();
        var type = Has("ContentType") ? Ps.Str(this["ContentType"]) : given.Length > 0 ? given[0] : method == "POST" ? "application/x-www-form-urlencoded" : null;
        byte[] bytes;
        if (Has("InFile")) bytes = File.ReadAllBytes(Full(Ps.Str(this["InFile"])));
        else if (body is null) { if (method is not ("POST" or "PUT" or "PATCH")) return null; bytes = System.Array.Empty<byte>(); }
        else if (body is byte[] ready) bytes = ready;
        else
        {
            var encoding = Encoding.UTF8;
            if (type is not null && MediaTypeHeaderValue.TryParse(type, out var parsed) && parsed.CharSet is { Length: > 0 } name) { try { encoding = Encoding.GetEncoding(name.Trim('"')); } catch (ArgumentException) { } }
            bytes = encoding.GetBytes(body is IDictionary form ? Form(form) : body is System.Xml.XmlNode node ? node.OuterXml : Ps.Str(body));
        }
        var content = new ByteArrayContent(bytes);
        if (type is not null) content.Headers.TryAddWithoutValidation("Content-Type", type);
        return content;
    }

    private static void Head(HttpRequestMessage request, string name, string value)
    {
        var headers = name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) || name.Equals("Expires", StringComparison.OrdinalIgnoreCase) || name.Equals("Last-Modified", StringComparison.OrdinalIgnoreCase) || name.Equals("Allow", StringComparison.OrdinalIgnoreCase) ? request.Content?.Headers : (HttpHeaders)request.Headers;
        if (headers is null) return;
        headers.Remove(name);
        headers.TryAddWithoutValidation(name, value);
    }

    private static RuntimeException Unencrypted() => new("The cmdlet cannot protect plain text secrets sent over unencrypted connections. To suppress this warning and send plain text secrets over unencrypted networks, reissue the command specifying the AllowUnencryptedAuthentication parameter.");

    /// <summary>A password or token only goes over an encrypted connection, unless the script says otherwise.</summary>
    private (string? Header, ICredentials? Credentials) Authorize(Uri target)
    {
        var kind = Has("Authentication") ? Ps.Str(this["Authentication"]).ToLowerInvariant() : "none";
        var credential = this["Credential"] as PSCredential;
        if ((kind != "none" || credential is not null) && target.Scheme != "https" && !On("AllowUnencryptedAuthentication"))
            throw Unencrypted();
        switch (kind)
        {
            case "none": return (null, credential?.GetNetworkCredential());
            case "basic":
                if (credential is null) throw new RuntimeException("The cmdlet cannot run because the following parameter is not specified: Credential. The supplied Authentication type requires a Credential. Specify Credential, then retry.");
                var known = credential.GetNetworkCredential();
                return ("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credential.UserName}:{known?.Password}")), null);
            case "bearer" or "oauth":
                if (this["Token"] is not System.Security.SecureString token) throw new RuntimeException("The cmdlet cannot run because the following parameter is not specified: Token. The supplied Authentication type requires a Token. Specify Token, then retry.");
                return ("Bearer " + Secrets.Reveal(token), null);
            default: throw new RuntimeException($"The authentication type '{kind}' is not supported.");
        }
    }

    /// <summary>A failed request ends the statement. PowerShell shows it whatever -ErrorAction says.</summary>
    private static void Refuse(Exception error, string? details)
    {
        throw new RuntimeException(details ?? error.Message, error) { Thrown = new PsErrorRecord(error) { ErrorDetails = details is null ? null : new PsErrorDetails(details) } };
    }

    private void Ping(object? value)
    {
        if (!On("Quiet")) throw RuntimeException.Unsupported("Test-Connection without -Quiet is not supported in a compiled script.");
        var limit = (Has("TimeoutSeconds") ? Number("TimeoutSeconds") : 5) * 1000;
        foreach (var name in Ps.Items(value).Select(Ps.Str))
        {
            var reached = false;
            if (Has("TcpPort"))
            {
                using var client = new System.Net.Sockets.TcpClient();
                try { reached = client.ConnectAsync(name, Number("TcpPort")).Wait(limit) && client.Connected; }
                catch (AggregateException) { }
            }
            else
                for (var left = Has("Count") ? Number("Count") : 4; left > 0; left--)
                {
                    using var ping = new System.Net.NetworkInformation.Ping();
                    try { reached |= ping.Send(name, limit).Status == System.Net.NetworkInformation.IPStatus.Success; }
                    catch (System.Net.NetworkInformation.PingException) { break; }
                    if (left > 1) System.Threading.Thread.Sleep(1000);
                }
            Next.Write(Ps.Box(reached));
        }
    }
}
