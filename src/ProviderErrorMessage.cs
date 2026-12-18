using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Supervertaler.Core
{
    /// <summary>What went wrong with a request to an AI provider, as far as the reply tells.</summary>
    public enum ProviderErrorKind
    {
        Unknown,
        NoCredit,
        BadKey,
        NotAllowed,
        RateLimited,
        Overloaded,
        ModelNotFound,
        RequestTooLarge,
        ContentBlocked,
        TimedOut,
        NoConnection,
        LocalServerNotRunning,
        LocalModelMissing,
    }

    /// <summary>
    /// A provider's refusal in plain words. <see cref="Message"/> is for the
    /// translator; <see cref="Details"/> is the one line support needs (status,
    /// error type, request id). Neither ever holds the response body as it
    /// came, an API key or anything from the request.
    /// </summary>
    public sealed class ProviderError
    {
        public ProviderErrorKind Kind { get; internal set; }
        /// <summary>The label the caller gave ("Claude", "OpenRouter", ...).</summary>
        public string Provider { get; internal set; }
        /// <summary>HTTP status; 0 when no reply came at all.</summary>
        public int Status { get; internal set; }
        public string Message { get; internal set; }
        public string Details { get; internal set; }
        /// <summary>The provider's own error type or code, cleaned; may be empty.</summary>
        public string ErrorType { get; internal set; }
        public string RequestId { get; internal set; }
        public int? RetryAfterSeconds { get; internal set; }
        /// <summary>The provider's own sentence, cleaned and capped; null when it gave none.</summary>
        public string ProviderMessage { get; internal set; }
        public string Model { get; internal set; }

        /// <summary>What is shown: the message, then the details line.</summary>
        public string Text =>
            string.IsNullOrEmpty(Details) ? Message : Message + "\n\nDetails: " + Details;

        /// <summary>One line for a diagnostic log. No body, no key, no prompt.</summary>
        public string LogLine
        {
            get
            {
                var sb = new StringBuilder();
                sb.Append(Provider).Append(" API error ").Append(Status)
                  .Append(": kind=").Append(Kind);
                if (!string.IsNullOrEmpty(ErrorType)) sb.Append(" type=").Append(ErrorType);
                if (!string.IsNullOrEmpty(RequestId)) sb.Append(" request=").Append(RequestId);
                if (!string.IsNullOrEmpty(Model)) sb.Append(" model=").Append(Model);
                if (RetryAfterSeconds.HasValue) sb.Append(" retryAfterS=").Append(RetryAfterSeconds.Value);
                if (!string.IsNullOrEmpty(ProviderMessage)) sb.Append(" said=\"").Append(ProviderMessage).Append('"');
                return sb.ToString();
            }
        }
    }

    /// <summary>
    /// A failed request to an AI provider. Still an HttpRequestException, as
    /// these failures always were, so nothing that catches them changes; its
    /// Message is <see cref="ProviderError.Text"/>.
    /// </summary>
    public class LlmApiException : HttpRequestException
    {
        public ProviderError Error { get; }

        public LlmApiException(ProviderError error, Exception inner = null)
            : base(error != null ? error.Text : "The AI request failed.", inner)
        {
            Error = error;
        }

        /// <summary>For a message with a lead of its own in front of the explanation.</summary>
        public LlmApiException(string message, ProviderError error, Exception inner = null)
            : base(message, inner)
        {
            Error = error;
        }
    }

    /// <summary>
    /// Turns an AI provider's error reply into one or two plain sentences: what
    /// happened and what the translator can do. The one place this is done, for
    /// every provider and every feature (<see cref="LlmClient"/> throws what it
    /// returns; the model list in the settings uses it too).
    ///
    /// Stateless. Reads at most <see cref="MaxBodyChars"/> of a body, so its
    /// cost does not grow with what a server sends back.
    /// </summary>
    public static class ProviderErrorMessage
    {
        /// <summary>
        /// Receives <see cref="ProviderError.LogLine"/> for every failed request.
        /// Set by the host to its diagnostic log; null means no logging.
        /// </summary>
        public static Action<string> Log { get; set; }

        internal const int MaxBodyChars = 16 * 1024;
        internal const int MaxSaidChars = 300;

        // ─── Who the providers are, and where their pages are ────────────────
        //
        // Page names and addresses as each provider's own documentation gives
        // them (checked 2026-12-18). A place we are not sure of is left out
        // rather than guessed: the sentence then says "on the provider's
        // billing page".

        private sealed class Facts
        {
            public string Name;          // who refused, as a sentence subject
            public string Billing;       // "under Billing in the Claude Console (platform.claude.com)"
            public string Keys;          // "under API keys in the Claude Console (platform.claude.com)"
            public string Limits;        // where a spending limit is raised, when that is another page
            public bool Local;           // runs on the user's own computer
            public bool Custom;          // an address the user typed
        }

        private static Facts FactsFor(string provider)
        {
            var p = (provider ?? "").Trim().ToLowerInvariant();
            if (p.Contains("claude") || p.Contains("anthropic"))
                return new Facts
                {
                    Name = "Anthropic",
                    Billing = "on the Billing page of the Claude Console (platform.claude.com/spending/billing)",
                    Limits = "on the Spend limits page of the Claude Console (platform.claude.com/spending/spend-limits)",
                    Keys = "in the Claude Console (platform.claude.com)",
                };
            if (p.Contains("openrouter"))
                return new Facts
                {
                    Name = "OpenRouter",
                    Billing = "on the Credits page of your OpenRouter account (openrouter.ai/credits)",
                    Keys = "in your OpenRouter account (openrouter.ai)",
                };
            if (p.Contains("custom"))
                return new Facts { Name = "your custom AI provider", Custom = true };
            if (p.Contains("openai"))
                return new Facts
                {
                    Name = "OpenAI",
                    Billing = "on the Billing page of the OpenAI platform (platform.openai.com/settings/organization/billing)",
                    Limits = "on the Limits page of the OpenAI platform (platform.openai.com/settings/organization/limits)",
                    Keys = "on the API keys page of the OpenAI platform (platform.openai.com/settings/organization/api-keys)",
                };
            if (p.Contains("gemini") || p.Contains("google"))
                return new Facts
                {
                    Name = "Google (Gemini)",
                    Billing = "on the Billing page of Google AI Studio (aistudio.google.com/billing)",
                    Keys = "on the API keys page of Google AI Studio (aistudio.google.com/apikeys)",
                };
            if (p.Contains("grok") || p.Contains("xai"))
                return new Facts
                {
                    Name = "xAI (Grok)",
                    Billing = "under Billing in the xAI Console (console.x.ai)",
                    Keys = "in the xAI Console (console.x.ai)",
                };
            if (p.Contains("mistral"))
                return new Facts
                {
                    Name = "Mistral",
                    Keys = "on the API keys page of the Mistral console (console.mistral.ai/api-keys)",
                };
            if (p.Contains("deepseek"))
                return new Facts
                {
                    Name = "DeepSeek",
                    Billing = "on the Top up page of the DeepSeek platform (platform.deepseek.com/top_up)",
                    Keys = "on the API keys page of the DeepSeek platform (platform.deepseek.com/api_keys)",
                };
            if (p.Contains("ollama"))
                return new Facts { Name = "Ollama", Local = true };
            var given = CleanToken(provider, 40, allowSpaces: true);
            return new Facts { Name = given.Length > 0 ? given : "the AI provider" };
        }

        // "your custom AI provider" at the start of a sentence; a name ("xAI") is left as it is.
        private static string Cap(string s) =>
            s != null && (s.StartsWith("your ", StringComparison.Ordinal) || s.StartsWith("the ", StringComparison.Ordinal))
                ? char.ToUpper(s[0], CultureInfo.InvariantCulture) + s.Substring(1)
                : s;

        // ─── The one function ────────────────────────────────────────────────

        /// <summary>
        /// Explains a provider's reply to a failed request.
        /// </summary>
        /// <param name="provider">A provider key ("claude") or label ("Claude", "Custom OpenAI").</param>
        /// <param name="status">The HTTP status. 200 for an error object inside a successful reply.</param>
        /// <param name="body">The response body as it came; may be null, HTML, cut off or huge.</param>
        /// <param name="model">The model asked for, to name it; optional.</param>
        /// <param name="requestId">The request-id response header, when there was one.</param>
        /// <param name="retryAfter">The retry-after response header, when there was one.</param>
        /// <param name="apiKey">The key the request used, so it can never be echoed; optional.</param>
        public static ProviderError Explain(string provider, int status, string body,
            string model = null, string requestId = null, string retryAfter = null, string apiKey = null)
        {
            var facts = FactsFor(provider);
            var read = Read(body, apiKey);
            var kind = Classify(status, read, facts);

            var error = new ProviderError
            {
                Kind = kind,
                Provider = string.IsNullOrWhiteSpace(provider) ? "AI provider" : CleanToken(provider.Trim(), 40, allowSpaces: true),
                Status = status,
                Model = CleanToken(model, 80),
                ErrorType = read.TypeAndCode,
                RequestId = CleanToken(!string.IsNullOrWhiteSpace(requestId) ? requestId : read.RequestId, 80),
                ProviderMessage = read.Said,
                RetryAfterSeconds = kind == ProviderErrorKind.RateLimited || kind == ProviderErrorKind.Overloaded
                    ? WaitSeconds(retryAfter, read)
                    : null,
            };
            error.Message = Sentence(error, facts, read);
            error.Details = DetailsLine(error, read);
            return error;
        }

        /// <summary>
        /// Explains a request that got no reply: no network, a refused connection
        /// (a local server that is not running), a broken secure connection.
        /// </summary>
        /// <param name="endpoint">The server's address, for a local or custom server; optional.</param>
        public static ProviderError ExplainNoReply(string provider, Exception failure, string endpoint = null, string model = null)
        {
            var facts = FactsFor(provider);
            WebExceptionStatus? web = null;
            SocketError? socket = null;
            for (var e = failure; e != null; e = e.InnerException)
            {
                if (web == null && e is WebException we) web = we.Status;
                if (socket == null && e is SocketException se) socket = se.SocketErrorCode;
            }

            var where = CleanEndpoint(endpoint);
            var local = facts.Local || IsLocalAddress(where);
            var refused = web == WebExceptionStatus.ConnectFailure || socket == SocketError.ConnectionRefused;

            var error = new ProviderError
            {
                Provider = string.IsNullOrWhiteSpace(provider) ? "AI provider" : CleanToken(provider.Trim(), 40, allowSpaces: true),
                Status = 0,
                Model = CleanToken(model, 80),
                ErrorType = web.HasValue ? web.Value.ToString() : (socket.HasValue ? socket.Value.ToString() : ""),
            };

            if (local && (refused || web == null))
            {
                error.Kind = ProviderErrorKind.LocalServerNotRunning;
                error.Message = facts.Local
                    ? "Ollama is not answering" + (where != null ? " at " + where : "") + ". Start Ollama, or check its address " +
                      "under Settings > AI Settings, then try again."
                    : "The AI server" + (where != null ? " at " + where : "") + " is not answering. Start it, or check its address " +
                      "under Settings > AI Settings, then try again.";
            }
            else if (web == WebExceptionStatus.SecureChannelFailure || web == WebExceptionStatus.TrustFailure)
            {
                error.Kind = ProviderErrorKind.NoConnection;
                error.Message = "A secure connection to " + facts.Name + " could not be set up. This is usually a company proxy, " +
                                "VPN or antivirus that inspects web traffic: try another network, or ask your IT support.";
            }
            else
            {
                error.Kind = ProviderErrorKind.NoConnection;
                error.Message = "Could not reach " + facts.Name + (facts.Custom && where != null ? " at " + where : "") +
                                ". Check your internet connection (and any VPN, proxy or firewall), then try again.";
            }

            var parts = new List<string> { error.Provider, "no reply" };
            if (error.ErrorType.Length > 0) parts.Add(error.ErrorType);
            error.Details = string.Join(", ", parts);
            return error;
        }

        /// <summary>
        /// True when a body with a successful status is in fact a refusal: an
        /// error object where the reply should be, or a safety block. For the
        /// places that could not find the reply's text and want to know why.
        /// </summary>
        public static bool IsErrorReply(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return false;
            var read = Read(body, null);
            return read.HasErrorObject || read.Blocked;
        }

        // ─── Reading the body ────────────────────────────────────────────────

        private sealed class Reading
        {
            public string Said;            // the provider's own sentence, cleaned and capped
            public string SaidLower = "";  // for matching, from the uncapped text
            public string Codes = "";      // type, code, status, reason: lower case, space separated
            public string TypeAndCode = "";// for the details line, as given
            public string RequestId;
            public int? RetrySeconds;
            public bool Html;
            public string HtmlTitle;
            public bool Empty;
            public bool HasErrorObject;
            public bool Blocked;           // a safety block in a successful reply
        }

        private static Reading Read(string body, string apiKey)
        {
            var r = new Reading();
            if (string.IsNullOrWhiteSpace(body)) { r.Empty = true; return r; }

            var text = body.Length > MaxBodyChars ? body.Substring(0, MaxBodyChars) : body;
            var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');

            if (trimmed.StartsWith("<", StringComparison.Ordinal))
            {
                r.Html = true;
                var title = Regex.Match(trimmed, @"<title[^>]*>\s*([^<]{1,200})", RegexOptions.IgnoreCase);
                if (title.Success) r.HtmlTitle = CleanSaid(WebUtility.HtmlDecode(title.Groups[1].Value), apiKey, 80);
                return r;
            }

            string said = null;
            var codes = new List<string>();
            var parsed = false;

            if (trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    var root = new JavaScriptSerializer { MaxJsonLength = MaxBodyChars * 2, RecursionLimit = 32 }
                        .DeserializeObject(trimmed);
                    // Gemini's streamed endpoints wrap the error in an array.
                    if (root is object[] list && list.Length > 0) root = list[0];
                    if (root is Dictionary<string, object> map)
                    {
                        parsed = true;
                        said = FromObject(map, codes, r);
                    }
                }
                catch { /* cut off or not JSON after all: the patterns below */ }
            }

            if (!parsed)
            {
                // Cut-off JSON, or JSON inside something else: take what can be found.
                // Anything that starts as JSON is never shown as if it were a sentence.
                var looksJson = trimmed[0] == '{' || trimmed[0] == '[' || trimmed[0] == '}' || trimmed[0] == ']'
                    || trimmed.IndexOf("{\"", StringComparison.Ordinal) >= 0;
                if (looksJson)
                {
                    said = Find(trimmed, "message") ?? Find(trimmed, "detail") ?? Find(trimmed, "error");
                    foreach (var key in new[] { "type", "code", "status", "reason" })
                    {
                        // The outer "type":"error" of Anthropic's envelope says nothing.
                        foreach (Match m in Regex.Matches(trimmed, "\"" + key + "\"\\s*:\\s*\"([^\"\\\\]{1,80})\""))
                            if (m.Groups[1].Value != "error") codes.Add(m.Groups[1].Value);
                    }
                    r.HasErrorObject = trimmed.IndexOf("\"error\"", StringComparison.Ordinal) >= 0;
                    r.RequestId = Find(trimmed, "request_id");
                    var delay = Find(trimmed, "retryDelay");
                    if (delay != null) r.RetrySeconds = ParseDuration(delay);
                }
                else
                {
                    // Plain text from a gateway or a local server.
                    said = trimmed;
                }
            }

            // A safety block that came with a successful status.
            var block = Regex.Match(trimmed, "\"blockReason\"\\s*:\\s*\"([A-Z_]{2,40})\"");
            var finish = Regex.Match(trimmed,
                "\"finish_?[rR]eason\"\\s*:\\s*\"(SAFETY|PROHIBITED_CONTENT|BLOCKLIST|SPII|RECITATION|content_filter)\"");
            if (block.Success) { r.Blocked = true; codes.Add("blockReason " + block.Groups[1].Value); }
            else if (finish.Success) { r.Blocked = true; codes.Add("finishReason " + finish.Groups[1].Value); }

            r.SaidLower = (said ?? "").ToLowerInvariant();
            r.Said = CleanSaid(said, apiKey, MaxSaidChars);

            var shown = new List<string>();
            var lower = new StringBuilder();
            foreach (var c in codes)
            {
                var clean = CleanToken(c, 60, allowSpaces: true);
                if (string.IsNullOrEmpty(clean)) continue;
                lower.Append(' ').Append(clean.ToLowerInvariant());
                // A bare HTTP status as the code (Gemini, OpenRouter) is already in the line.
                if (!shown.Contains(clean) && shown.Count < 3 && !Regex.IsMatch(clean, @"^\d{3}$")) shown.Add(clean);
            }
            r.Codes = lower.ToString();
            r.TypeAndCode = string.Join(" / ", shown);
            return r;
        }

        /// <summary>The error shapes the providers use, in one walk. Returns the provider's sentence.</summary>
        private static string FromObject(Dictionary<string, object> root, List<string> codes, Reading r)
        {
            string said = null;
            r.RequestId = Str(root, "request_id") ?? Str(root, "requestId");

            if (root.TryGetValue("error", out var errorValue) && errorValue != null)
            {
                r.HasErrorObject = true;
                if (errorValue is Dictionary<string, object> err)
                {
                    // Anthropic {type,message}; OpenAI and compatibles {message,type,code};
                    // Gemini {code,message,status,details[]}; OpenRouter {code,message,metadata}.
                    said = Str(err, "message");
                    AddCode(codes, err, "type");
                    AddCode(codes, err, "code");
                    AddCode(codes, err, "status");
                    r.RequestId = r.RequestId ?? Str(err, "request_id");
                    // Anthropic: error.details.error_code ("enforced_spend_limit_reached").
                    if (err.TryGetValue("details", out var detailMap) && detailMap is Dictionary<string, object> dm)
                        AddCode(codes, dm, "error_code");
                    if (err.TryGetValue("details", out var details) && details is object[] items)
                        foreach (var item in items)
                        {
                            if (!(item is Dictionary<string, object> d)) continue;
                            AddCode(codes, d, "reason");
                            var delay = Str(d, "retryDelay");
                            if (delay != null) r.RetrySeconds = ParseDuration(delay);
                        }
                    if (err.TryGetValue("metadata", out var meta) && meta is Dictionary<string, object> md)
                    {
                        // OpenRouter moderation: metadata.reasons[]. Its presence is the signal.
                        if (md.ContainsKey("reasons") || md.ContainsKey("flagged_input")) codes.Add("moderation");
                        // Its budget refusal: metadata.limit_usd.
                        if (md.ContainsKey("limit_usd")) codes.Add("spend_limit");
                        AddCode(codes, md, "error_type");
                    }
                }
                else if (errorValue is string errorText)
                {
                    // Ollama {"error":"..."}; some gateways too.
                    said = errorText;
                }
            }

            // OpenRouter inside a 200: choices[0].error with finish_reason "error".
            if (said == null && root.TryGetValue("choices", out var choices) && choices is object[] cl && cl.Length > 0
                && cl[0] is Dictionary<string, object> choice
                && choice.TryGetValue("error", out var choiceError) && choiceError is Dictionary<string, object> ce)
            {
                r.HasErrorObject = true;
                said = Str(ce, "message");
                AddCode(codes, ce, "code");
                if (ce.TryGetValue("metadata", out var cm) && cm is Dictionary<string, object> cmd) AddCode(codes, cmd, "error_type");
            }

            if (said == null)
            {
                // Mistral {"message":...,"request_id":...} or {"object":"error","message":...,"type":...,"code":...};
                // FastAPI-style {"detail":"..."} or {"detail":[{"msg":...}]}.
                said = Str(root, "message") ?? Str(root, "error_description") ?? Str(root, "msg");
                if (said == null && root.TryGetValue("detail", out var detail))
                {
                    if (detail is string ds) said = ds;
                    else if (detail is object[] dl && dl.Length > 0 && dl[0] is Dictionary<string, object> first)
                        said = Str(first, "msg") ?? Str(first, "message");
                }
                if (said != null || Str(root, "object") == "error")
                {
                    r.HasErrorObject = r.HasErrorObject || Str(root, "object") == "error" || root.ContainsKey("detail");
                    var type = Str(root, "type");
                    if (type != null && type != "error") codes.Add(type);
                    AddCode(codes, root, "code");
                }
            }
            return said;
        }

        private static string Str(Dictionary<string, object> map, string key)
        {
            if (!map.TryGetValue(key, out var value) || value == null) return null;
            if (value is string s) return s.Length == 0 ? null : s;
            if (value is int || value is long || value is decimal || value is double)
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            return null;
        }

        private static void AddCode(List<string> codes, Dictionary<string, object> map, string key)
        {
            var value = Str(map, key);
            if (value != null) codes.Add(value);
        }

        private static string Find(string text, string key)
        {
            var m = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)(\"|$)");
            if (!m.Success || m.Groups[1].Length == 0) return null;
            return Unescape(m.Groups[1].Value);
        }

        private static string Unescape(string s)
        {
            s = Regex.Replace(s, @"\\u([0-9a-fA-F]{4})",
                m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());
            return s.Replace("\\n", " ").Replace("\\r", " ").Replace("\\t", " ")
                    .Replace("\\\"", "\"").Replace("\\/", "/").Replace("\\\\", "\\");
        }

        // ─── Keeping secrets and JSON out of what is shown ───────────────────

        private static readonly Regex KeyLike = new Regex(
            @"\b(sk-ant-|sk-or-|sk-proj-|sk-|xai-|gsk_|AIza|csk-|pplx-|r8_|hf_)[A-Za-z0-9_\-\*\.]{6,}" +
            @"|(?<=\bBearer\s)[A-Za-z0-9_\-\.=]{8,}" +
            @"|(?<=[?&]key=)[A-Za-z0-9_\-]{8,}",
            RegexOptions.Compiled);

        /// <summary>
        /// A provider's sentence made safe to show: one line, no JSON, nothing
        /// that looks like a key, capped. Null when nothing is left.
        /// </summary>
        internal static string CleanSaid(string said, string apiKey, int cap)
        {
            if (string.IsNullOrWhiteSpace(said)) return null;
            var s = said;

            // The key this request used, wherever it is echoed.
            if (!string.IsNullOrEmpty(apiKey) && apiKey.Length >= 8)
                s = s.Replace(apiKey, "[API key]");
            // And anything else shaped like one: its first characters say which
            // key is meant, the rest is nobody's business.
            s = KeyLike.Replace(s, m =>
            {
                var prefix = m.Groups[1].Success ? m.Groups[1].Value : "";
                return prefix + "…[rest of key hidden]";
            });

            // JSON inside the sentence (a gateway passing on another server's
            // body): the sentence ends where it starts.
            var json = s.IndexOf("{\"", StringComparison.Ordinal);
            if (json >= 0) s = s.Substring(0, json);
            json = s.IndexOf("[{", StringComparison.Ordinal);
            if (json >= 0) s = s.Substring(0, json);

            var sb = new StringBuilder(Math.Min(s.Length, cap + 8));
            var space = false;
            foreach (var ch in s)
            {
                if (char.IsWhiteSpace(ch) || char.IsControl(ch)) { space = sb.Length > 0; continue; }
                if (space) { sb.Append(' '); space = false; }
                sb.Append(ch);
                if (sb.Length >= cap) { sb.Append('…'); break; }
            }
            var result = sb.ToString().TrimEnd(' ', ':', ',', '-', '(');
            return result.Length == 0 ? null : result;
        }

        /// <summary>An identifier (model, type, request id) reduced to harmless characters.</summary>
        private static string CleanToken(string value, int cap, bool allowSpaces = false)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var sb = new StringBuilder();
            foreach (var ch in value.Trim())
            {
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.' || ch == ':' || ch == '/' || ch == '@'
                    || (allowSpaces && ch == ' '))
                    sb.Append(ch);
                if (sb.Length >= cap) break;
            }
            return KeyLike.Replace(sb.ToString(), m => (m.Groups[1].Success ? m.Groups[1].Value : "") + "…");
        }

        private static string CleanEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return null;
            // Scheme, host and port only: a path or query can hold a key.
            if (Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
                return uri.Scheme + "://" + uri.Host + (uri.IsDefaultPort ? "" : ":" + uri.Port);
            return null;
        }

        private static bool IsLocalAddress(string endpoint)
        {
            if (endpoint == null) return false;
            return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
                && (uri.IsLoopback || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase));
        }

        // ─── Deciding what it was ────────────────────────────────────────────

        /// <summary>
        /// The phrases providers use for "the input is more than the model can
        /// read". Only believed with a 400, a 413 or an error inside a 200: a 401
        /// or a 429 is never a size refusal, whatever its text. A 400 about the
        /// OUTPUT limit ("max_tokens ... maximum allowed") matches none of them.
        /// </summary>
        private static readonly string[] SizePhrases =
        {
            "prompt is too long",            // Anthropic
            "request_too_large",             // Anthropic
            "context_length_exceeded",       // OpenAI and compatible servers
            "maximum context length",        // OpenAI and compatible servers
            "context window",                // OpenAI, OpenRouter, local servers
            "input token count",             // Gemini
            "input is too long",
            "payload_too_large",             // OpenRouter
            "too many input tokens",
        };

        // Lower case: matched against the provider's codes and its sentence.
        private static readonly string[] NoCreditSigns =
        {
            "insufficient_quota", "credit_balance_exhausted", "billing_error", "billing_not_active", "payment_required",
            "credit balance is too low", "insufficient balance", "insufficient credits", "insufficient funds",
        };
        private static readonly string[] SpendLimitSigns =
        {
            "spend_limit", "usage_limit_exceeded", "billing_hard_limit", "api usage limits",
        };
        private static readonly string[] BillingOffSigns =
        {
            "enable billing", "billing is not enabled", "billing to be enabled", "billing disabled",
            "free tier is not available", "free_tier_verification_required",
        };

        private static readonly string[] RegionSigns =
        {
            "location is not supported", "country, region, or territory not supported", "unsupported_country_region_territory",
        };

        private static bool Has(Reading r, params string[] needles)
        {
            foreach (var n in needles)
                if (r.Codes.IndexOf(n, StringComparison.Ordinal) >= 0 || r.SaidLower.IndexOf(n, StringComparison.Ordinal) >= 0)
                    return true;
            return false;
        }

        private static ProviderErrorKind Classify(int status, Reading r, Facts facts)
        {
            // What the status alone settles.
            if (status == 401) return ProviderErrorKind.BadKey;
            if (status == 402) return ProviderErrorKind.NoCredit;
            if (status == 413) return ProviderErrorKind.RequestTooLarge;
            if (status == 429)
                return Has(r, NoCreditSigns) || Has(r, SpendLimitSigns)
                    ? ProviderErrorKind.NoCredit
                    : ProviderErrorKind.RateLimited;

            if (r.Blocked) return ProviderErrorKind.ContentBlocked;

            // A web page where JSON should be: a proxy or gateway speaking, so
            // only the status means anything.
            if (r.Html)
                return status >= 500 ? ProviderErrorKind.Overloaded
                     : status == 404 && facts.Custom ? ProviderErrorKind.ModelNotFound
                     : ProviderErrorKind.Unknown;

            // A local server and a model it does not have.
            if (facts.Local && r.SaidLower.Contains("model") &&
                (status == 404 || Has(r, "not found", "try pulling", "pull the model")))
                return ProviderErrorKind.LocalModelMissing;

            if (Has(r, NoCreditSigns) || Has(r, SpendLimitSigns) || Has(r, BillingOffSigns))
                return ProviderErrorKind.NoCredit;

            if (status == 400 || status == 200 || status == 422)
                foreach (var phrase in SizePhrases)
                    if (Has(r, phrase)) return ProviderErrorKind.RequestTooLarge;

            if (Has(r, "content_policy_violation", "content_filter", "moderation", "safety system", "safety filter",
                    "content management policy", "responsibleaipolicyviolation")
                || r.Codes.Contains(" refusal"))
                return ProviderErrorKind.ContentBlocked;

            if (Has(r, "invalid_api_key", "api_key_invalid", "authentication_error", "unauthenticated",
                    "api key not valid", "invalid api key", "incorrect api key", "invalid x-api-key", "no auth credentials", "reported as leaked")
                || r.Codes.Contains(" authentication"))
                return ProviderErrorKind.BadKey;

            if (Has(r, "model_not_found", "model not found", "not a valid model", "no endpoints found",
                    "does not have access to model", "model does not exist", "unknown model", "invalid model")
                || (r.SaidLower.Contains("model") && Has(r, "not_found_error", "not_found", "does not exist", "is not found", "not supported for")))
                return ProviderErrorKind.ModelNotFound;
            if (status == 404) return ProviderErrorKind.ModelNotFound;

            if (status == 403 || Has(r, "permission_error", "permission_denied") || Has(r, RegionSigns))
                return ProviderErrorKind.NotAllowed;

            if (Has(r, "rate_limit", "resource_exhausted", "too many requests", "too_many_requests", "quota_exceeded"))
                return ProviderErrorKind.RateLimited;
            if (status == 408 || status == 504 || Has(r, "deadline_exceeded", "timeout", "timed out"))
                return ProviderErrorKind.TimedOut;
            // The last four as codes only: "internal" in a sentence proves nothing.
            if (status >= 500 || Has(r, "overloaded")
                || r.Codes.Contains("unavailable") || r.Codes.Contains("server_error")
                || r.Codes.Contains("api_error") || r.Codes.Contains(" internal"))
                return ProviderErrorKind.Overloaded;

            return ProviderErrorKind.Unknown;
        }

        // ─── Saying it ───────────────────────────────────────────────────────

        private const string SettingsPlace = "Settings > AI Settings";

        private static string Sentence(ProviderError e, Facts f, Reading r)
        {
            var name = f.Name;
            var model = string.IsNullOrEmpty(e.Model) ? null : "“" + e.Model + "”";

            switch (e.Kind)
            {
                case ProviderErrorKind.NoCredit:
                    if (Has(r, BillingOffSigns))
                        return Cap(name) + " refused the request because billing is not set up for this API key. " +
                               "Set it up " + (f.Billing ?? "on the provider's billing page") + ", then try again.";
                    if (Has(r, SpendLimitSigns) && !Has(r, NoCreditSigns))
                        return Cap(name) + " refused the request because your account has reached its spending limit. " +
                               "Raise the limit " + (f.Limits ?? f.Billing ?? "on the provider's billing page") +
                               ", or wait until the limit starts again.";
                    return Cap(name) + " refused the request because your account has no credit left. Add credit " +
                           (f.Billing ?? "on the provider's billing page") + ", then try again.";

                case ProviderErrorKind.BadKey:
                    return Cap(name) + " did not accept the API key. Check the key under " + SettingsPlace +
                           ": it may be mistyped, expired or deleted" +
                           (f.Keys != null ? "; you can make a new one " + f.Keys + "." : ".");

                case ProviderErrorKind.NotAllowed:
                    if (Has(r, RegionSigns))
                        return Cap(name) + " does not offer this service in your country or region with this API key. " +
                               "Use another provider, or check " + (f.Billing != null ? "the options " + f.Billing : "the provider's terms") + ".";
                    return Cap(name) + " refused the request: this API key is not allowed to do it. Check the key's permissions" +
                           (f.Keys != null ? " " + f.Keys : "") + ", or use another key.";

                case ProviderErrorKind.RateLimited:
                    return Cap(name) + " turned the request away because your account has reached its limit for a given time " +
                           "(rate limit). " +
                           (e.RetryAfterSeconds.HasValue
                               ? "Try again in " + Wait(e.RetryAfterSeconds.Value) + "."
                               : "Wait a minute and try again; if it keeps happening, send less at a time or check your usage limits" +
                                 (f.Billing != null && !f.Local ? " with " + name : "") + ".");

                case ProviderErrorKind.Overloaded:
                    if (r.Html)
                        return "An error page came back instead of an answer (error " + e.Status + "), from " + name +
                               " or from a proxy or gateway on the way. Try again in a few minutes.";
                    if (f.Local)
                        return "Ollama ran into a problem while answering (error " + e.Status + ")" +
                               (r.Said != null ? ". It said: “" + r.Said + "”" : ". Try again; a smaller model or a shorter text may help.");
                    return Cap(name) + " is overloaded or temporarily unavailable – the problem is at their end. " +
                           (e.RetryAfterSeconds.HasValue ? "Try again in " + Wait(e.RetryAfterSeconds.Value) : "Try again in a few minutes") +
                           ", or use another model or provider for now.";

                case ProviderErrorKind.ModelNotFound:
                    if (f.Custom)
                        return "The server did not find " + (model != null ? "the model " + model : "the model or the address") +
                               ". Check the model name and the base URL under " + SettingsPlace + ".";
                    return Cap(name) + " does not offer " + (model != null ? "the model " + model : "the model that was asked for") +
                           " to your account: the name may be wrong, the model may have been retired, or your account has no access to it. " +
                           "Choose another model under " + SettingsPlace + ".";

                case ProviderErrorKind.LocalModelMissing:
                    return "Ollama has not downloaded " + (model != null ? "the model " + model : "this model") + " yet. " +
                           (model != null
                               ? "Open a command window and run “ollama pull " + e.Model + "”, or choose a model you already have under " + SettingsPlace + "."
                               : "Download it with “ollama pull”, or choose a model you already have under " + SettingsPlace + ".");

                case ProviderErrorKind.RequestTooLarge:
                    return "The request is too large for " + (model ?? "this model") + ": more text was sent than it can read at once. " +
                           "Send less (a smaller batch or less context), or choose a model that can take in more.";

                case ProviderErrorKind.ContentBlocked:
                    return Cap(name) + " blocked the request with its safety filter, so no answer came back. " +
                           "If this is ordinary translation text, try again with another model or provider.";

                case ProviderErrorKind.TimedOut:
                    return Cap(name) + " took too long to answer and dropped the request. Try again; if it keeps happening, " +
                           "send less text at a time or use a faster model.";

                default:
                    if (r.Html)
                        return "An error page came back instead of an answer (error " + e.Status + "), from " + name +
                               " or from a proxy or gateway on the way. Try again; if it keeps happening, check your VPN or proxy.";
                    if (r.Said != null)
                        return (e.Status == 200
                                   ? Cap(name) + " answered with an error instead of a reply."
                                   : e.Status == 400 || e.Status == 422
                                       ? Cap(name) + " did not accept the request."
                                       : Cap(name) + " could not carry out the request (error " + e.Status + ").") +
                               " It said: “" + r.Said + "”";
                    return Cap(name) + " returned an error without saying why (error " + e.Status + "). Try again; if it keeps " +
                           "happening, send the Details line below to Supervertaler support.";
            }
        }

        private static string DetailsLine(ProviderError e, Reading r)
        {
            var parts = new List<string> { e.Provider, "HTTP " + e.Status };
            if (!string.IsNullOrEmpty(e.ErrorType)) parts.Add(e.ErrorType);
            if (r.Html) parts.Add("an HTML page" + (r.HtmlTitle != null ? " (“" + r.HtmlTitle + "”)" : ""));
            else if (r.Empty) parts.Add("empty reply");
            if (!string.IsNullOrEmpty(e.RequestId)) parts.Add("request " + e.RequestId);
            return string.Join(", ", parts);
        }

        // ─── How long to wait ────────────────────────────────────────────────

        private static int? WaitSeconds(string retryAfterHeader, Reading r)
        {
            if (!string.IsNullOrWhiteSpace(retryAfterHeader))
            {
                var h = retryAfterHeader.Trim();
                if (double.TryParse(h, NumberStyles.Float, CultureInfo.InvariantCulture, out var secs))
                    return Sane(secs);
                if (DateTimeOffset.TryParse(h, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
                    return Sane((when - DateTimeOffset.UtcNow).TotalSeconds);
            }
            if (r.RetrySeconds.HasValue) return r.RetrySeconds;
            // "Please try again in 20s." / "in 1m30s" / "in 6ms" / "in 2.5 seconds"
            var m = Regex.Match(r.SaidLower, @"(?:try again|retry) in ((?:\d+(?:\.\d+)?\s*(?:ms|milliseconds?|s|secs?|seconds?|m|mins?|minutes?|h|hours?)\s*)+)");
            return m.Success ? ParseDuration(m.Groups[1].Value) : null;
        }

        private static int? ParseDuration(string text)
        {
            double total = 0;
            var any = false;
            foreach (Match m in Regex.Matches(text.ToLowerInvariant(),
                         @"(\d+(?:\.\d+)?)\s*(ms|milliseconds?|s|secs?|seconds?|m|mins?|minutes?|h|hours?)"))
            {
                if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) continue;
                var unit = m.Groups[2].Value;
                if (unit.StartsWith("ms") || unit.StartsWith("mill")) total += n / 1000.0;
                else if (unit.StartsWith("s")) total += n;
                else if (unit.StartsWith("m")) total += n * 60;
                else total += n * 3600;
                any = true;
            }
            return any ? Sane(total) : null;
        }

        private static int? Sane(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0) return null;
            if (seconds > 7 * 24 * 3600) return null;   // nonsense: say nothing rather than "in 3 years"
            return Math.Max(1, (int)Math.Ceiling(seconds));
        }

        private static string Wait(int seconds)
        {
            if (seconds <= 1) return "a moment";
            if (seconds < 90) return seconds + " seconds";
            if (seconds < 90 * 60) return "about " + (int)Math.Round(seconds / 60.0) + " minutes";
            return "about " + (int)Math.Round(seconds / 3600.0) + " hours";
        }
    }
}
