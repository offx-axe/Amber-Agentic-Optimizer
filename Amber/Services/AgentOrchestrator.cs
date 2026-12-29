using System.Collections.ObjectModel;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aether.Models;
using Microsoft.Win32;
using Windows.Security.Credentials;

namespace Aether.Services;

public enum AiProvider
{
    NvidiaNim = 0,
    Gemini = 1,
}

/// <summary>
/// Dual-provider AI agent orchestrator supporting NVIDIA NIM (OpenAI-compatible SSE streaming,
/// reasoning_effort, multimodal image_url, and tool calls) and Google Gemini function calling.
/// </summary>
public sealed class AgentOrchestrator : ObservableBase
{
    public static AgentOrchestrator Instance { get; } = new();

    private const string GeminiVaultResource = "Aether.Gemini";
    private const string NvidiaVaultResource = "Aether.Nvidia";
    private const string VaultUser = "api-key";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };
    private static readonly HashSet<string> ReadOnlyTools = new(StringComparer.Ordinal)
    {
        "get_system_telemetry", "list_services", "list_startup_apps",
        "get_network_status", "get_storage_status", "list_restore_points",
        "get_system_tweaks_status", "get_memory_status", "adb_list_emulators",
        "get_hardware_msi", "check_windows_health"
    };

    private readonly List<JsonObject> _geminiHistory = new();
    private readonly List<JsonObject> _nvidiaHistory = new();
    private readonly Dictionary<ChatItem, TaskCompletionSource<bool>> _pendingApprovals = new();
    private bool _isRunning, _geminiConnected, _nvidiaConnected;
    private string _activityText = "";
    private CancellationTokenSource? _cts;

    private static readonly string[] NvidiaFallbackModels =
    {
        "nvidia/nemotron-3.5-super-vl-120b-a12b",
        "nvidia/nemotron-3.5-lightning-30b-a3b",
        "mistralai/mistral-large-4-1t-a52b",
    };

    public ObservableCollection<ChatItem> Messages { get; } = new();
    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }
    public string ActivityText { get => _activityText; private set => Set(ref _activityText, value); }

    public AiProvider ActiveProvider
    {
        get => Enum.IsDefined(typeof(AiProvider), SettingsService.Instance.Data.ProviderIndex)
            ? (AiProvider)SettingsService.Instance.Data.ProviderIndex
            : AiProvider.NvidiaNim;
        set
        {
            if ((int)value != SettingsService.Instance.Data.ProviderIndex)
            {
                SettingsService.Instance.Data.ProviderIndex = (int)value;
                SettingsService.Instance.Save();
            }
            NotifyProviderProps();
        }
    }

    public int ProviderIndex
    {
        get => (int)ActiveProvider;
        set => ActiveProvider = Enum.IsDefined(typeof(AiProvider), value) ? (AiProvider)value : AiProvider.NvidiaNim;
    }

    public bool GeminiConnected
    {
        get => _geminiConnected;
        set { if (Set(ref _geminiConnected, value)) NotifyProviderProps(); }
    }

    public bool NvidiaConnected
    {
        get => _nvidiaConnected;
        set { if (Set(ref _nvidiaConnected, value)) NotifyProviderProps(); }
    }

    public bool IsConnected => ActiveProvider == AiProvider.NvidiaNim ? NvidiaConnected : GeminiConnected;
    public string ConnectionStatusText => IsConnected ? "Connected" : "Not connected";
    public string ActiveProviderTitle => ActiveProvider == AiProvider.NvidiaNim
        ? ShortModelName(SettingsService.Instance.Data.NvidiaModel)
        : "Gemini Flash";
    public string ActiveProviderSubtitle => ActiveProvider == AiProvider.NvidiaNim
        ? $"NVIDIA NIM · {SettingsService.Instance.Data.NvidiaModel} · streaming + vision + tools"
        : $"Google Gemini · {SettingsService.Instance.Data.GeminiModel} · tool calling";

    public string GeminiModel => SettingsService.Instance.Data.GeminiModel;

    public void NotifyProviderProps()
    {
        Raise(nameof(ActiveProvider));
        Raise(nameof(ProviderIndex));
        Raise(nameof(IsConnected));
        Raise(nameof(ConnectionStatusText));
        Raise(nameof(ActiveProviderTitle));
        Raise(nameof(ActiveProviderSubtitle));
    }

    private static string ShortModelName(string model)
    {
        if (string.IsNullOrWhiteSpace(model)) return "NVIDIA NIM";
        int slash = model.IndexOf('/');
        string tail = slash >= 0 && slash + 1 < model.Length ? model[(slash + 1)..] : model;
        return tail.Length > 20 ? tail[..20] : tail;
    }

    public void RequestStop()
    {
        _cts?.Cancel();
        foreach (var kv in _pendingApprovals.ToList())
        {
            kv.Key.State = ToolState.Denied;
            kv.Key.Output = "Cancelled by user.";
            kv.Value.TrySetResult(false);
        }
        _pendingApprovals.Clear();
        IsRunning = false;
    }

    public void ClearChat()
    {
        RequestStop();
        Messages.Clear();
        _geminiHistory.Clear();
        _nvidiaHistory.Clear();
    }

    public void ResolveApproval(ChatItem item, bool approved)
    {
        if (_pendingApprovals.TryGetValue(item, out var tcs))
        {
            _pendingApprovals.Remove(item);
            tcs.TrySetResult(approved);
        }
    }

    // ----- API keys in Windows Credential Locker -----
    private static void SaveVaultKey(string resource, string key)
    {
        var v = new PasswordVault();
        try { foreach (var c in v.FindAllByResource(resource)) v.Remove(c); } catch { }
        v.Add(new PasswordCredential(resource, VaultUser, key));
    }

    private static string? LoadVaultKey(string resource)
    {
        try { var c = new PasswordVault().Retrieve(resource, VaultUser); c.RetrievePassword(); return c.Password; }
        catch { return null; }
    }

    public static void SaveKey(string key) => SaveVaultKey(GeminiVaultResource, key);
    public static string? LoadKey() => LoadVaultKey(GeminiVaultResource);
    public static void SaveNvidiaKey(string key) => SaveVaultKey(NvidiaVaultResource, key);
    public static string? LoadNvidiaKey() => LoadVaultKey(NvidiaVaultResource);

    public async Task<(bool Ok, string Message)> TestKeyAsync(string key)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1");
            req.Headers.Add("x-goog-api-key", key);
            using var res = await Http.SendAsync(req);
            GeminiConnected = res.IsSuccessStatusCode;
            return (res.IsSuccessStatusCode, res.IsSuccessStatusCode ? "Gemini key accepted." : $"Rejected ({(int)res.StatusCode}).");
        }
        catch (Exception ex) { GeminiConnected = false; return (false, ex.Message); }
    }

    public async Task<(bool Ok, string Message)> TestNvidiaKeyAsync(string key)
    {
        try
        {
            string modelsUrl = DeriveModelsUrl(SettingsService.Instance.Data.NvidiaInvokeUrl);
            using var req = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var res = await Http.SendAsync(req);
            NvidiaConnected = res.IsSuccessStatusCode;
            return (res.IsSuccessStatusCode, res.IsSuccessStatusCode ? "NVIDIA NIM key accepted." : $"Rejected ({(int)res.StatusCode}).");
        }
        catch (Exception ex) { NvidiaConnected = false; return (false, ex.Message); }
    }

    public Task TestActiveKeyAsync()
    {
        if (ActiveProvider == AiProvider.NvidiaNim)
        {
            var k = LoadNvidiaKey();
            return k is { Length: > 0 } ? TestNvidiaKeyAsync(k) : Task.CompletedTask;
        }
        var gk = LoadKey();
        return gk is { Length: > 0 } ? TestKeyAsync(gk) : Task.CompletedTask;
    }

    private static string DeriveModelsUrl(string invokeUrl)
    {
        if (Uri.TryCreate(invokeUrl, UriKind.Absolute, out var uri))
        {
            int idx = uri.AbsolutePath.IndexOf("/v1/", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
                return $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath[..idx]}/v1/models";
            return $"{uri.Scheme}://{uri.Authority}/v1/models";
        }
        return "https://integrate.api.nvidia.com/v1/models";
    }

    // ----- Unified Chat Entry -----
    public Task SendAsync(string text) => SendAsync(text, null, null);

    public async Task SendAsync(string text, string? imageUrl, string? imageLabel)
    {
        bool hasImage = !string.IsNullOrWhiteSpace(imageUrl);
        if ((string.IsNullOrWhiteSpace(text) && !hasImage) || IsRunning) return;
        string trimmed = string.IsNullOrWhiteSpace(text) ? "What is in this image?" : text.Trim();

        Messages.Add(new ChatItem
        {
            IsUser = true,
            Text = trimmed,
            ImageLabel = hasImage ? (string.IsNullOrWhiteSpace(imageLabel) ? imageUrl! : imageLabel) : ""
        });

        if (ActiveProvider == AiProvider.NvidiaNim)
            await SendNvidiaAsync(trimmed, imageUrl);
        else
            await SendGeminiAsync(trimmed, imageUrl);
    }

    // ----- NVIDIA NIM OpenAI-compatible SSE + Vision + Tool Loop -----
    private async Task SendNvidiaAsync(string prompt, string? imageUrl)
    {
        var key = LoadNvidiaKey();
        if (string.IsNullOrEmpty(key))
        {
            Messages.Add(new ChatItem { Text = "No NVIDIA NIM API key is saved. Add one in Settings, then use Test Key." });
            return;
        }

        var cfg = SettingsService.Instance.Data;
        if (!string.IsNullOrWhiteSpace(imageUrl))
        {
            var parts = new JsonArray
            {
                new JsonObject { ["type"] = "text", ["text"] = prompt },
                new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = imageUrl }
                }
            };
            _nvidiaHistory.Add(new JsonObject { ["role"] = "user", ["content"] = parts });
        }
        else
        {
            _nvidiaHistory.Add(new JsonObject { ["role"] = "user", ["content"] = prompt });
        }

        _cts = new CancellationTokenSource();
        IsRunning = true;
        ActivityText = $"Connecting to {cfg.NvidiaModel}...";
        try
        {
            const int maxTurns = 8;
            for (int turn = 0; turn < maxTurns; turn++)
            {
                _cts.Token.ThrowIfCancellationRequested();

                bool stream = cfg.NvidiaStream;
                ActivityText = $"Waiting for {cfg.NvidiaModel}...";
                using var res = await SendNvidiaWithFallbackAsync(cfg, key, stream, _cts.Token);
                if (res is null) return;

                NvidiaConnected = true;
                ActivityText = stream ? "Streaming response..." : "Reading response...";
                var (content, reasoning, toolCalls) = stream
                    ? await ReadNvidiaSseAsync(res, _cts.Token)
                    : await ReadNvidiaJsonAsync(res, _cts.Token);

                var assistantHistory = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = string.IsNullOrEmpty(content) ? null : JsonValue.Create(content)
                };
                if (!string.IsNullOrEmpty(reasoning))
                    assistantHistory["reasoning_content"] = reasoning;

                if (toolCalls.Count > 0)
                {
                    var tcArray = new JsonArray();
                    foreach (var tc in toolCalls)
                    {
                        tcArray.Add(new JsonObject
                        {
                            ["id"] = tc.Id,
                            ["type"] = "function",
                            ["function"] = new JsonObject
                            {
                                ["name"] = tc.Name,
                                ["arguments"] = tc.ArgumentsJson
                            }
                        });
                    }
                    assistantHistory["tool_calls"] = tcArray;
                }
                _nvidiaHistory.Add(assistantHistory);

                if (toolCalls.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(content) && string.IsNullOrWhiteSpace(reasoning))
                        Messages.Add(new ChatItem { Text = "(empty reply from NVIDIA NIM)" });
                    return;
                }

                foreach (var tc in toolCalls)
                {
                    JsonObject argsObj;
                    try { argsObj = JsonNode.Parse(string.IsNullOrWhiteSpace(tc.ArgumentsJson) ? "{}" : tc.ArgumentsJson)?.AsObject() ?? new JsonObject(); }
                    catch { argsObj = new JsonObject(); }

                    var resultNode = await HandleToolCallAsync(tc.Name, argsObj, _cts.Token);
                    _nvidiaHistory.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = tc.Id,
                        ["name"] = tc.Name,
                        ["content"] = resultNode.ToJsonString()
                    });
                }
            }

            Messages.Add(new ChatItem { Text = "Stopped after maximum tool steps for safety." });
        }
        catch (OperationCanceledException)
        {
            Messages.Add(new ChatItem { Text = "Stopped." });
        }
        catch (Exception ex)
        {
            Messages.Add(new ChatItem { Text = "NVIDIA NIM request failed: " + ex.Message });
        }
        finally
        {
            ActivityText = "";
            IsRunning = false;
        }
    }

    private async Task<HttpResponseMessage?> SendNvidiaWithFallbackAsync(
        AetherSettings cfg, string key, bool stream, CancellationToken ct)
    {
        var candidates = new List<string> { cfg.NvidiaModel };
        foreach (var fb in NvidiaFallbackModels)
            if (!candidates.Contains(fb, StringComparer.OrdinalIgnoreCase))
                candidates.Add(fb);

        for (int i = 0; i < candidates.Count; i++)
        {
            string model = candidates[i];
            if (i > 0) ActivityText = $"{candidates[i - 1]} timed out — trying {model}...";

            var payload = BuildNvidiaPayload(cfg, stream, model);
            using var req = new HttpRequestMessage(HttpMethod.Post, cfg.NvidiaInvokeUrl)
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(stream ? "text/event-stream" : "application/json"));

            // Bound initial header wait to 18s so stalled models fall back instead of hanging for minutes.
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headerCts.CancelAfter(TimeSpan.FromSeconds(18));

            try
            {
                var res = await Http.SendAsync(req,
                    stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                    headerCts.Token);

                if (res.IsSuccessStatusCode)
                {
                    if (i > 0)
                    {
                        Messages.Add(new ChatItem { Text = $"Note: {candidates[0]} did not respond within 18s on NVIDIA NIM; switched to {model}." });
                        cfg.NvidiaModel = model;
                        SettingsService.Instance.Save();
                        NotifyProviderProps();
                    }
                    return res;
                }

                string errBody = await res.Content.ReadAsStringAsync(ct);
                res.Dispose();
                if ((int)res.StatusCode is 404 or 502 or 503 or 504 && i + 1 < candidates.Count)
                    continue;

                Messages.Add(new ChatItem
                {
                    Text = $"NVIDIA NIM ({model}) returned {(int)res.StatusCode} ({res.ReasonPhrase}). {(errBody.Length > 260 ? errBody[..260] : errBody)}"
                });
                return null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && i + 1 < candidates.Count)
            {
                continue;
            }
        }

        Messages.Add(new ChatItem { Text = "All configured NVIDIA NIM models timed out. Try again or switch provider in Settings." });
        return null;
    }

    private JsonObject BuildNvidiaPayload(AetherSettings cfg, bool stream, string? modelOverride = null)
    {
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = BuildSystemInstruction() }
        };
        foreach (var m in _nvidiaHistory)
            messages.Add(JsonNode.Parse(m.ToJsonString()));

        var body = new JsonObject
        {
            ["messages"] = messages,
            ["model"] = string.IsNullOrWhiteSpace(modelOverride) ? cfg.NvidiaModel : modelOverride,
            ["max_tokens"] = cfg.NvidiaMaxTokens > 0 ? cfg.NvidiaMaxTokens : 16384,
            ["seed"] = cfg.NvidiaSeed,
            ["stream"] = stream,
            ["tools"] = BuildOpenAiTools()
        };

        string effort = cfg.NvidiaReasoningEffort?.Trim().ToLowerInvariant() ?? "";
        if (effort is "low" or "medium" or "high")
            body["reasoning_effort"] = effort;

        return body;
    }

    private sealed class StreamingToolCall
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public StringBuilder Args { get; } = new();
        public string ArgumentsJson => Args.Length == 0 ? "{}" : Args.ToString();
    }

    private async Task<(string Content, string Reasoning, List<StreamingToolCall> ToolCalls)> ReadNvidiaSseAsync(
        HttpResponseMessage res, CancellationToken ct)
    {
        var contentSb = new StringBuilder();
        var reasoningSb = new StringBuilder();
        var toolMap = new SortedDictionary<int, StreamingToolCall>();
        ChatItem? liveItem = null;

        void EnsureLiveItem()
        {
            if (liveItem is null)
            {
                liveItem = new ChatItem();
                Messages.Add(liveItem);
            }
        }

        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith(':')) continue;
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;

            string data = line[5..].Trim();
            if (data == "[DONE]") break;

            JsonObject? chunk;
            try { chunk = JsonNode.Parse(data)?.AsObject(); }
            catch { continue; }

            if (chunk?["error"] is JsonNode errNode)
                throw new InvalidOperationException(errNode["message"]?.GetValue<string>() ?? errNode.ToJsonString());

            if (chunk?["choices"] is not JsonArray choices || choices.Count == 0) continue;
            var delta = choices[0]?["delta"]?.AsObject();
            if (delta is null) continue;

            string? rChunk = delta["reasoning_content"]?.GetValue<string>()
                          ?? delta["reasoning"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(rChunk))
            {
                reasoningSb.Append(rChunk);
                EnsureLiveItem();
                liveItem!.Reasoning = reasoningSb.ToString();
            }

            string? cChunk = delta["content"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(cChunk))
            {
                contentSb.Append(cChunk);
                EnsureLiveItem();
                liveItem!.Text = contentSb.ToString();
            }

            if (delta["tool_calls"] is JsonArray tcs)
            {
                foreach (var tcNode in tcs)
                {
                    if (tcNode is not JsonObject tcObj) continue;
                    int idx = tcObj["index"]?.GetValue<int>() ?? 0;
                    if (!toolMap.TryGetValue(idx, out var acc))
                    {
                        acc = new StreamingToolCall { Id = $"call_{idx}_{Guid.NewGuid():N}"[..16] };
                        toolMap[idx] = acc;
                    }
                    if (tcObj["id"]?.GetValue<string>() is { Length: > 0 } idVal) acc.Id = idVal;
                    if (tcObj["function"] is JsonObject fn)
                    {
                        if (fn["name"]?.GetValue<string>() is { Length: > 0 } fnName) acc.Name += fnName;
                        if (fn["arguments"]?.GetValue<string>() is string fnArgs) acc.Args.Append(fnArgs);
                    }
                }
            }
        }

        if (liveItem is not null)
        {
            liveItem.Text = liveItem.Text.Trim();
            liveItem.Reasoning = liveItem.Reasoning.Trim();
            if (string.IsNullOrWhiteSpace(liveItem.Text) && string.IsNullOrWhiteSpace(liveItem.Reasoning))
                Messages.Remove(liveItem);
        }

        return (contentSb.ToString(), reasoningSb.ToString(), toolMap.Values.Where(v => !string.IsNullOrEmpty(v.Name)).ToList());
    }

    private async Task<(string Content, string Reasoning, List<StreamingToolCall> ToolCalls)> ReadNvidiaJsonAsync(
        HttpResponseMessage res, CancellationToken ct)
    {
        string json = await res.Content.ReadAsStringAsync(ct);
        var root = JsonNode.Parse(json)?.AsObject();
        if (root?["choices"] is not JsonArray choices || choices.Count == 0)
            return ("", "", new List<StreamingToolCall>());
        var msg = choices[0]?["message"]?.AsObject();
        if (msg is null) return ("", "", new List<StreamingToolCall>());

        string content = msg["content"]?.GetValue<string>() ?? "";
        string reasoning = msg["reasoning_content"]?.GetValue<string>() ?? msg["reasoning"]?.GetValue<string>() ?? "";
        var calls = new List<StreamingToolCall>();

        if (msg["tool_calls"] is JsonArray tcs)
        {
            int idx = 0;
            foreach (var n in tcs)
            {
                if (n is not JsonObject obj) continue;
                var tc = new StreamingToolCall
                {
                    Id = obj["id"]?.GetValue<string>() ?? $"call_{idx++}",
                    Name = obj["function"]?["name"]?.GetValue<string>() ?? ""
                };
                tc.Args.Append(obj["function"]?["arguments"]?.GetValue<string>() ?? "{}");
                if (!string.IsNullOrEmpty(tc.Name)) calls.Add(tc);
            }
        }

        if (!string.IsNullOrWhiteSpace(content) || !string.IsNullOrWhiteSpace(reasoning))
            Messages.Add(new ChatItem { Text = content.Trim(), Reasoning = reasoning.Trim() });

        return (content, reasoning, calls);
    }

    // ----- Gemini Chat & Function Calling Loop -----
    private async Task SendGeminiAsync(string trimmed, string? imageUrl)
    {
        var key = LoadKey();
        if (string.IsNullOrEmpty(key))
        {
            Messages.Add(new ChatItem { Text = "No Gemini API key is saved. Add one in Settings, then use Test Key." });
            return;
        }

        var userParts = new JsonArray { new JsonObject { ["text"] = trimmed } };
        if (TryParseDataUri(imageUrl, out string mime, out string b64))
        {
            userParts.Add(new JsonObject
            {
                ["inline_data"] = new JsonObject { ["mime_type"] = mime, ["data"] = b64 }
            });
        }

        _geminiHistory.Add(new JsonObject { ["role"] = "user", ["parts"] = userParts });

        _cts = new CancellationTokenSource();
        IsRunning = true;
        try
        {
            const int maxTurns = 8;
            for (int turn = 0; turn < maxTurns; turn++)
            {
                _cts.Token.ThrowIfCancellationRequested();

                var payload = BuildGeminiPayload();
                using var req = new HttpRequestMessage(HttpMethod.Post,
                    $"https://generativelanguage.googleapis.com/v1beta/models/{GeminiModel}:generateContent")
                {
                    Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
                };
                req.Headers.Add("x-goog-api-key", key);

                using var res = await Http.SendAsync(req, _cts.Token);
                var json = await res.Content.ReadAsStringAsync(_cts.Token);
                if (!res.IsSuccessStatusCode)
                {
                    Messages.Add(new ChatItem { Text = $"Gemini returned {(int)res.StatusCode}. Check the API key and model name ({GeminiModel})." });
                    return;
                }

                GeminiConnected = true;
                var root = JsonNode.Parse(json)?.AsObject();
                var candidateContent = root?["candidates"]?[0]?["content"]?.AsObject();
                if (candidateContent is null)
                {
                    Messages.Add(new ChatItem { Text = "(empty reply from Gemini)" });
                    return;
                }

                _geminiHistory.Add(JsonNode.Parse(candidateContent.ToJsonString())!.AsObject());

                var parts = candidateContent["parts"]?.AsArray();
                if (parts is null || parts.Count == 0)
                {
                    Messages.Add(new ChatItem { Text = "(empty reply)" });
                    return;
                }

                var functionCalls = new List<(string Name, JsonObject Args)>();
                foreach (var p in parts)
                {
                    if (p is null) continue;
                    var textVal = p["text"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(textVal))
                        Messages.Add(new ChatItem { Text = textVal.Trim() });

                    if (p["functionCall"] is JsonObject fc)
                    {
                        string fnName = fc["name"]?.GetValue<string>() ?? "";
                        var fnArgs = fc["args"]?.AsObject() ?? new JsonObject();
                        if (!string.IsNullOrEmpty(fnName))
                            functionCalls.Add((fnName, fnArgs));
                    }
                }

                if (functionCalls.Count == 0) return;

                var responseParts = new JsonArray();
                foreach (var (fnName, fnArgs) in functionCalls)
                {
                    var resultNode = await HandleToolCallAsync(fnName, fnArgs, _cts.Token);
                    responseParts.Add(new JsonObject
                    {
                        ["functionResponse"] = new JsonObject
                        {
                            ["name"] = fnName,
                            ["response"] = resultNode
                        }
                    });
                }

                _geminiHistory.Add(new JsonObject { ["role"] = "user", ["parts"] = responseParts });
            }

            Messages.Add(new ChatItem { Text = "Stopped after maximum tool steps for safety." });
        }
        catch (OperationCanceledException)
        {
            Messages.Add(new ChatItem { Text = "Stopped." });
        }
        catch (Exception ex)
        {
            Messages.Add(new ChatItem { Text = "Request failed: " + ex.Message });
        }
        finally
        {
            IsRunning = false;
        }
    }

    private static bool TryParseDataUri(string? url, out string mime, out string base64)
    {
        mime = ""; base64 = "";
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return false;
        int semi = url.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase);
        if (semi <= 5) return false;
        mime = url[5..semi];
        base64 = url[(semi + 8)..];
        return !string.IsNullOrEmpty(base64);
    }

    private static string BuildSystemInstruction()
    {
        var safety = SafetyPolicy.Instance;
        return "You are Amber, an Agentic Optimizer assistant for Windows PC performance with real system diagnostic and tuning tools. " +
               $"Current execution context: OS=Windows, Privileges={safety.ElevationText}, Mode={safety.AutonomyLabel}, DryRun={safety.DryRun}. " +
               "Rules: (1) Inspect system state with read-only tools before recommending or applying changes. " +
               "(2) NEVER stop, disable, or modify anticheat services or processes (Vanguard vgc/vgk, EasyAntiCheat, BattlEye BEService/BEDaisy, FACEIT, EA AntiCheat). " +
               "(3) Prefer dedicated structured tools over run_powershell whenever available. " +
               "(4) Keep explanations concise, honest, and grounded in actual tool outputs.";
    }

    private JsonObject BuildGeminiPayload()
    {
        var contents = new JsonArray();
        foreach (var msg in _geminiHistory)
            contents.Add(JsonNode.Parse(msg.ToJsonString()));

        return new JsonObject
        {
            ["system_instruction"] = new JsonObject
            {
                ["parts"] = new JsonArray { new JsonObject { ["text"] = BuildSystemInstruction() } }
            },
            ["contents"] = contents,
            ["tools"] = new JsonArray
            {
                new JsonObject { ["function_declarations"] = BuildToolDeclarations(upperTypes: true) }
            }
        };
    }

    private async Task<JsonObject> HandleToolCallAsync(string name, JsonObject args, CancellationToken ct)
    {
        bool isReadOnly = ReadOnlyTools.Contains(name);
        string preview = args.Count == 0 ? $"{name}()" : $"{name}({args.ToJsonString()})";
        string reason = args["reason"]?.GetValue<string>()
            ?? (isReadOnly ? "Inspect live Windows state" : "Apply system optimization");

        if (SafetyPolicy.FindProtectedMention(args.ToJsonString()) is string blocked)
        {
            var blockedItem = new ChatItem
            {
                IsTool = true, ToolName = name, Reason = "Blocked by Amber SafetyPolicy",
                Script = preview, State = ToolState.Failed,
                Output = $"Refused: targets protected anticheat component '{blocked}'."
            };
            Messages.Add(blockedItem);
            return new JsonObject { ["ok"] = false, ["error"] = $"Blocked: '{blocked}' is protected by SafetyPolicy." };
        }

        AutonomyMode mode = SafetyPolicy.Instance.Autonomy;
        bool needsApproval = mode switch
        {
            AutonomyMode.FullControl => false,
            AutonomyMode.SmartAuto => !isReadOnly,
            _ => true,
        };

        var item = new ChatItem
        {
            IsTool = true,
            ToolName = name,
            Reason = reason,
            Script = preview,
            State = needsApproval ? ToolState.AwaitingApproval : ToolState.Running,
        };
        Messages.Add(item);

        if (needsApproval)
        {
            ActivityText = $"Awaiting approval: {name}...";
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingApprovals[item] = tcs;
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            bool approved = await tcs.Task;
            if (!approved)
            {
                item.State = ToolState.Denied;
                item.Output = "Denied by user.";
                return new JsonObject { ["ok"] = false, ["denied"] = true, ["message"] = "User denied this tool call." };
            }
        }

        ActivityText = $"Running {name}...";
        item.State = ToolState.Running;
        var (ok, output) = await ExecuteToolAsync(name, args, isReadOnly);
        item.Output = output;
        item.State = ok ? ToolState.Done : ToolState.Failed;
        return new JsonObject { ["ok"] = ok, ["output"] = output };
    }

    private static async Task<(bool Ok, string Output)> ExecuteToolAsync(string name, JsonObject args, bool isReadOnly)
    {
        try
        {
            if (isReadOnly)
            {
                return name switch
                {
                    "get_system_telemetry" => (true, await ToolGetTelemetryAsync()),
                    "list_services" => (true, await Task.Run(() => ToolListServices(args))),
                    "list_startup_apps" => (true, await Task.Run(ToolListStartup)),
                    "get_network_status" => (true, await ToolGetNetworkAsync()),
                    "get_storage_status" => (true, await Task.Run(ToolGetStorage)),
                    "list_restore_points" => await ToolListRestorePointsAsync(),
                    "get_system_tweaks_status" => (true, await Task.Run(SystemTweaksService.ReadStateAsync) is var st ? JsonSerializer.Serialize(st) : "{}"),
                    "get_memory_status" => (true, await Task.Run(ToolGetMemoryStatus)),
                    "adb_list_emulators" => (true, await ToolListEmulatorsAsync(args)),
                    "get_hardware_msi" => (true, JsonSerializer.Serialize(await Task.Run(HardwareInterruptService.ScanGpuAndNetworkDevices))),
                    "check_windows_health" => await Task.Run(SystemTweaksService.CheckWindowsHealthAsync),
                    _ => (false, $"Unknown read-only tool: {name}"),
                };
            }

            string label = $"Agent: {name}";
            string capturedOut = "";
            bool ok = await SafetyPolicy.Instance.RunAsync(label, async () =>
            {
                var res = name switch
                {
                    "set_power_plan" => await ToolSetPowerPlanAsync(args),
                    "set_cpu_power_setting" => await ToolSetCpuSettingAsync(args),
                    "set_system_tweak" => await ToolSetSystemTweakAsync(args),
                    "manage_service" => await ToolManageServiceAsync(args),
                    "set_network_tweak" => await ToolSetNetworkTweakAsync(args),
                    "set_dns_servers" => await ToolSetDnsAsync(args),
                    "clean_storage_targets" => await ToolCleanStorageAsync(args),
                    "clean_ram" => await ToolCleanRamAsync(args),
                    "adb_manage_emulator" => await ToolAdbManageAsync(args),
                    "set_msi_mode" => await ToolSetMsiModeAsync(args),
                    "set_foreground_boost" => ToolSetForegroundBoost(args),
                    "create_restore_point" => await ToolCreateRestorePointAsync(args),
                    "run_powershell" => await ToolRunPowerShellAsync(args),
                    _ => (false, $"Unknown tool: {name}"),
                };
                capturedOut = res.Item2;
                return res;
            });

            if (SafetyPolicy.Instance.DryRun)
                return (true, $"[DRY RUN] Simulated {name}. Nothing on Windows was modified.");
            return (ok, string.IsNullOrWhiteSpace(capturedOut) ? (ok ? "Completed." : "Failed.") : capturedOut);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // ----- Read-only tool implementations -----
    private static async Task<string> ToolGetTelemetryAsync()
    {
        var tele = new TelemetryService();
        tele.SampleCpuPercent();
        await Task.Delay(250);
        double? cpu = tele.SampleCpuPercent();
        var ram = tele.SampleRam();
        var disk = tele.SampleSystemDisk();
        var hw = tele.SampleHardware();
        var pwr = await PowerControlService.ReadSnapshotAsync();
        var tr = TimerResolutionService.Instance.Query();

        return JsonSerializer.Serialize(new
        {
            cpuPercent = cpu is double c ? Math.Round(c, 1) : (double?)null,
            cpuName = hw.CpuName,
            cpuTempC = hw.CpuTempC,
            cpuClockMhz = hw.CpuClockMhz,
            gpuName = hw.GpuName,
            gpuLoadPercent = hw.GpuLoadPercent,
            gpuTempC = hw.GpuTempC,
            ramUsedGb = ram is RamSample r ? Math.Round(r.UsedGb, 1) : (double?)null,
            ramTotalGb = ram is RamSample rt ? Math.Round(rt.TotalGb, 1) : (double?)null,
            diskUsedGb = disk is DiskSample d ? Math.Round(d.UsedGb, 0) : (double?)null,
            diskTotalGb = disk is DiskSample dt ? Math.Round(dt.TotalGb, 0) : (double?)null,
            driveSmart = hw.DriveSmartHealth,
            driveTempC = hw.DriveTempC,
            activePowerScheme = pwr.ActiveSchemeName,
            coreParkingMinPct = pwr.MinCoresPercent,
            boostModeIndex = pwr.BoostMode,
            pcieAspmIndex = pwr.PcieAspm,
            timerResolutionMs = Math.Round(tr.CurrentMs, 2),
            isElevated = SafetyPolicy.Instance.IsElevated
        });
    }

    private static string ToolGetMemoryStatus()
    {
        var ram = RamCleanerService.Instance.GetMemoryInfo();
        var top = RamCleanerService.Instance.GetTopProcesses(10)
            .Select(p => new { pid = p.Pid, name = p.Name, workingSetMb = p.WorkingSetMb, isProtected = p.IsProtected });
        return JsonSerializer.Serialize(new { memory = ram, topProcesses = top });
    }

    private static async Task<string> ToolListEmulatorsAsync(JsonObject args)
    {
        var emus = await AdbBridgeService.Instance.DiscoverEmulatorsAsync();
        string? endpoint = args["endpoint"]?.GetValue<string>();
        bool listApps = args["include_packages"]?.GetValue<bool>() ?? true;

        var connected = emus.FirstOrDefault(e => e.IsConnected);
        string? adbExe = AdbBridgeService.FindAnyAdbExe(emus);
        string? serial = !string.IsNullOrWhiteSpace(endpoint) ? endpoint : connected?.DeviceSerial;

        List<object> packages = new();
        AdbDeviceTelemetry? tel = null;
        if (listApps && !string.IsNullOrWhiteSpace(adbExe) && !string.IsNullOrWhiteSpace(serial))
        {
            tel = await AdbBridgeService.Instance.GetDeviceTelemetryAsync(adbExe, serial);
            var (ok, pkgs, _) = await AdbBridgeService.Instance.ListPackagesAsync(adbExe, serial);
            if (ok)
                packages = pkgs.Select(p => (object)new { package = p.PackageName, category = p.Category, notes = p.Notes, recommendedBloat = p.IsRecommendedBloat }).ToList();
        }

        return JsonSerializer.Serialize(new
        {
            adbBinary = adbExe ?? "",
            emulators = emus.Select(e => new { engine = e.EngineName, instance = e.InstanceKey, name = e.DisplayName, endpoint = e.Endpoint, adbEnabledInConf = e.AdbEnabledInConf, running = e.IsProcessRunning, connected = e.IsConnected }),
            device = tel,
            packageCount = packages.Count,
            packages = packages.Take(80)
        });
    }

    private static string ToolListServices(JsonObject args)
    {
        string filter = args["filter"]?.GetValue<string>() ?? "";
        bool runningOnly = args["running_only"]?.GetValue<bool>() ?? false;
        var items = new List<object>();
        foreach (var s in ServiceController.GetServices())
        {
            try
            {
                bool running = s.Status == ServiceControllerStatus.Running;
                if (runningOnly && !running) continue;
                if (!string.IsNullOrWhiteSpace(filter) &&
                    !s.ServiceName.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !s.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                items.Add(new
                {
                    name = s.ServiceName,
                    display = s.DisplayName,
                    running,
                    startType = s.StartType.ToString(),
                    isProtected = SafetyPolicy.IsProtectedService(s.ServiceName)
                });
            }
            catch { }
            finally { s.Dispose(); }
        }
        return JsonSerializer.Serialize(items.Take(60));
    }

    private static string ToolListStartup()
    {
        var list = new List<object>();
        foreach (var (hive, src) in new[] { (Registry.CurrentUser, "HKCU"), (Registry.LocalMachine, "HKLM") })
        {
            using var run = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            using var appr = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
            if (run is null) continue;
            foreach (var n in run.GetValueNames().Where(x => !string.IsNullOrEmpty(x)))
            {
                bool enabled = !(appr?.GetValue(n) is byte[] b && b.Length > 0 && (b[0] & 1) == 1);
                list.Add(new { name = n, source = src, enabled, command = run.GetValue(n)?.ToString() ?? "" });
            }
        }
        return JsonSerializer.Serialize(list);
    }

    private static async Task<string> ToolGetNetworkAsync()
    {
        var state = await NetworkControlService.ReadStateAsync();
        long? pingMs = null;
        try { using var p = new Ping(); var r = await p.SendPingAsync("1.1.1.1", 1000); if (r.Status == IPStatus.Success) pingMs = r.RoundtripTime; } catch { }
        return JsonSerializer.Serialize(new
        {
            pingCloudflareMs = pingMs,
            nagleDisabled = state.NagleDisabled,
            interruptModerationDisabled = state.InterruptModDisabled,
            dnsCacheTuned = state.DnsCacheTuned,
            qosGamingEnabled = state.QosGamingEnabled,
            qosReserveRemoved = state.QosReserveRemoved,
            lowLatencyProfileEnabled = state.LowLatencyProfileEnabled,
            smbUnthrottled = state.SmbUnthrottled,
            tcpRscOptimized = state.TcpRscOptimized,
            nicPowerSavingDisabled = state.NicPowerSavingDisabled
        });
    }

    private static string ToolGetStorage()
    {
        var tele = new TelemetryService();
        var d = tele.SampleSystemDisk();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        long SizeOf(string p)
        {
            if (!Directory.Exists(p)) return 0;
            long sum = 0;
            try { foreach (var f in new DirectoryInfo(p).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })) try { sum += f.Length; } catch { } } catch { }
            return sum;
        }
        return JsonSerializer.Serialize(new
        {
            systemDrive = d is DiskSample ds ? new { usedGb = Math.Round(ds.UsedGb, 1), totalGb = Math.Round(ds.TotalGb, 1) } : null,
            targets = new[]
            {
                new { id = "d3d", name = "DirectX Shader Cache", mb = Math.Round(SizeOf(Path.Combine(local, "D3DSCache")) / 1048576.0, 1) },
                new { id = "temp", name = "User Temp Files", mb = Math.Round(SizeOf(Path.GetTempPath()) / 1048576.0, 1) },
                new { id = "wu", name = "Windows Update Cache", mb = Math.Round(SizeOf(@"C:\Windows\SoftwareDistribution\Download") / 1048576.0, 1) },
            }
        });
    }

    private static async Task<(bool Ok, string Out)> ToolListRestorePointsAsync()
    {
        var (code, o, err) = await ProcessRunner.PowerShellAsync("Get-ComputerRestorePoint | Select-Object Description,SequenceNumber,CreationTime | ConvertTo-Json -Compress");
        return (code == 0, code == 0 ? (string.IsNullOrWhiteSpace(o) ? "[]" : o.Trim()) : err.Trim());
    }

    // ----- Mutating tool implementations -----
    private static Task<(bool, string)> ToolSetPowerPlanAsync(JsonObject args)
    {
        string plan = (args["plan"]?.GetValue<string>() ?? "balanced").ToLowerInvariant();
        return plan switch
        {
            "ultimate" => PowerControlService.ActivatePlanAsync(PowerControlService.UltimateGuid, "Ultimate Performance"),
            "high" => PowerControlService.ActivatePlanAsync(PowerControlService.HighPerfGuid, "High performance"),
            "powersaver" => PowerControlService.ActivatePlanAsync(PowerControlService.PowerSaverGuid, "Power saver"),
            _ => PowerControlService.ActivatePlanAsync(PowerControlService.BalancedGuid, "Balanced"),
        };
    }

    private static Task<(bool, string)> ToolSetCpuSettingAsync(JsonObject args)
    {
        string setting = (args["setting"]?.GetValue<string>() ?? "").ToLowerInvariant();
        string val = (args["value"]?.ToString() ?? "").Trim().Trim('"').ToLowerInvariant();
        return setting switch
        {
            "core_parking_min" when int.TryParse(val, out int pct) => PowerControlService.SetCoreParkingMinCoresAsync(pct),
            "boost_mode" => PowerControlService.SetBoostModeAsync(val switch { "efficient_aggressive" => 1, "disabled" => 2, _ => 0 }),
            "pcie_aspm" => PowerControlService.SetPcieAspmAsync(val switch { "moderate" => 1, "maximum" => 2, _ => 0 }),
            "idle_disable" => PowerControlService.SetIdleDisableAsync(val is "true" or "1"),
            "timer_resolution_ms" => Task.FromResult(val == "default"
                ? (TimerResolutionService.Instance.Reset() is var r0 ? (r0.Ok, r0.Message) : (false, ""))
                : double.TryParse(val, out double ms)
                    ? (TimerResolutionService.Instance.SetMilliseconds(ms) is var r1 ? (r1.Ok, r1.Message) : (false, ""))
                    : (false, "Invalid timer_resolution_ms value.")),
            _ => Task.FromResult((false, $"Unsupported setting '{setting}'.")),
        };
    }

    private static async Task<(bool, string)> ToolManageServiceAsync(JsonObject args)
    {
        string svc = args["service_name"]?.GetValue<string>() ?? "";
        string action = (args["action"]?.GetValue<string>() ?? "").ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(svc)) return (false, "service_name is required.");
        if (SafetyPolicy.IsProtectedService(svc)) return (false, $"Service '{svc}' is protected.");

        string scArgs = action switch
        {
            "start" => $"start {svc}",
            "stop" => $"stop {svc}",
            "manual" => $"config {svc} start= demand",
            "disable" => $"config {svc} start= disabled",
            "restore" => $"config {svc} start= {(SettingsService.Instance.GetOriginalServiceStartType(svc) == "Automatic" ? "auto" : "demand")}",
            _ => "",
        };
        if (string.IsNullOrEmpty(scArgs)) return (false, $"Invalid action '{action}'.");
        var (code, o, err) = await ProcessRunner.RunAsync("sc.exe", scArgs);
        return (code == 0, code == 0 ? $"{svc}: {action} succeeded." : (err + o).Trim());
    }

    private static Task<(bool, string)> ToolSetSystemTweakAsync(JsonObject args)
    {
        string tweak = (args["tweak"]?.GetValue<string>() ?? "").ToLowerInvariant();
        string val = (args["value"]?.ToString() ?? "true").Trim().Trim('"').ToLowerInvariant();
        bool enabled = val is "true" or "1" or "on" or "enable";
        return tweak switch
        {
            "markc_1to1" => SystemTweaksService.SetMarkC1To1Async(enabled),
            "keyboard_response" => SystemTweaksService.SetKeyboardResponseAsync(enabled),
            "desktop_response" => SystemTweaksService.SetDesktopResponsiveAsync(enabled),
            "disable_gamedvr" => SystemTweaksService.SetGameDvrDisabledAsync(enabled),
            "disable_global_fso" => SystemTweaksService.SetGlobalFsoDisabledAsync(enabled),
            "priority_separation" => SystemTweaksService.SetPrioritySeparationAsync(val switch { "26" or "0x26" => 1, "28" or "0x28" => 2, _ => 0 }),
            "disable_energy_telemetry" => SystemTweaksService.SetEnergyTelemetryDisabledAsync(enabled),
            "disable_fast_startup" => SystemTweaksService.SetFastStartupDisabledAsync(enabled),
            "disable_hibernation" => SystemTweaksService.SetHibernationDisabledAsync(enabled),
            "disable_ntfs_8dot3" => SystemTweaksService.SetNtfs8dot3DisabledAsync(enabled),
            "ensure_trim" => SystemTweaksService.EnsureTrimEnabledAsync(),
            "disable_paging_executive" => SystemTweaksService.SetPagingExecutiveDisabledAsync(enabled),
            "disable_memory_compression" => SystemTweaksService.SetMemoryCompressionDisabledAsync(enabled),
            "disable_background_uwp" => SystemTweaksService.SetBackgroundUwpDisabledAsync(enabled),
            "disable_consumer_ads" => SystemTweaksService.SetConsumerAdsDisabledAsync(enabled),
            "hags" => SystemTweaksService.SetHagsEnabledAsync(enabled),
            "game_mode" => SystemTweaksService.SetGameModeEnabledAsync(enabled),
            "windowed_opt" => SystemTweaksService.SetWindowedOptEnabledAsync(enabled),
            "disable_mpo" => SystemTweaksService.SetMpoDisabledAsync(enabled),
            "disable_hvci" => SystemTweaksService.SetHvciDisabledAsync(enabled),
            "disable_telemetry" => SystemTweaksService.SetTelemetryDisabledAsync(enabled),
            "disable_search_bloat" => SystemTweaksService.SetSearchBloatDisabledAsync(enabled),
            "disable_nv_telemetry" => SystemTweaksService.SetNvidiaTelemetryDisabledAsync(enabled),
            "reset_bcd_timers" => SystemTweaksService.ResetBcdTimersAsync(),
            _ => Task.FromResult((false, $"Unknown system tweak '{tweak}'.")),
        };
    }

    private static Task<(bool, string)> ToolSetNetworkTweakAsync(JsonObject args)
    {
        string tweak = (args["tweak"]?.GetValue<string>() ?? "").ToLowerInvariant();
        bool enabled = args["enabled"]?.GetValue<bool>() ?? true;
        return tweak switch
        {
            "nagle" => NetworkControlService.SetNagleDisabledAsync(enabled),
            "interrupt_moderation" => NetworkControlService.SetInterruptModerationAsync(enabled),
            "dns_cache" => NetworkControlService.SetDnsCacheTuningAsync(enabled),
            "qos_gaming" => NetworkControlService.SetQosGamingPriorityAsync(enabled),
            "qos_bw" => NetworkControlService.SetQosReserveRemovedAsync(enabled),
            "low_latency" => NetworkControlService.SetLowLatencyProfileAsync(enabled),
            "smb_throttle" => NetworkControlService.SetSmbUnthrottledAsync(enabled),
            "tcp_rsc" => NetworkControlService.SetTcpRscLowLatencyAsync(enabled),
            "nic_eee" => NetworkControlService.SetNicPowerSavingDisabledAsync(enabled),
            _ => Task.FromResult((false, $"Unknown tweak '{tweak}'.")),
        };
    }

    private static Task<(bool, string)> ToolSetDnsAsync(JsonObject args)
    {
        string p = (args["provider"]?.GetValue<string>() ?? "dhcp").ToLowerInvariant();
        return p switch
        {
            "cloudflare" => NetworkControlService.SetDnsServersAsync("Cloudflare", new[] { "1.1.1.1", "1.0.0.1" }),
            "google" => NetworkControlService.SetDnsServersAsync("Google", new[] { "8.8.8.8", "8.8.4.4" }),
            "quad9" => NetworkControlService.SetDnsServersAsync("Quad9", new[] { "9.9.9.9", "149.112.112.112" }),
            "dhcp" => NetworkControlService.ResetDnsToDhcpAsync(),
            _ => Task.FromResult((false, $"Unknown DNS provider '{p}'.")),
        };
    }

    private static Task<(bool, string)> ToolCleanStorageAsync(JsonObject args)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["d3d"] = new[] { Path.Combine(local, "D3DSCache") },
            ["temp"] = new[] { Path.GetTempPath() },
            ["wu"] = new[] { @"C:\Windows\SoftwareDistribution\Download" },
            ["browser"] = new[] { Path.Combine(local, @"Google\Chrome\User Data\Default\Cache"), Path.Combine(local, @"Microsoft\Edge\User Data\Default\Cache") },
        };
        var ids = args["target_ids"]?.AsArray().Select(n => n?.GetValue<string>() ?? "").Where(map.ContainsKey).ToList() ?? new();
        if (ids.Count == 0) return Task.FromResult((false, "No valid target_ids provided."));

        return Task.Run(() =>
        {
            long freed = 0; int skipped = 0;
            foreach (var id in ids)
                foreach (var dir in map[id].Where(Directory.Exists))
                    foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                        try { long len = f.Length; f.Delete(); freed += len; } catch { skipped++; }
            return (true, $"Freed {CleanupTarget.Format(freed)} ({skipped} files in use skipped).");
        });
    }

    private static async Task<(bool, string)> ToolCleanRamAsync(JsonObject args)
    {
        bool workingSets = args["trim_working_sets"]?.GetValue<bool>() ?? true;
        bool standby = args["purge_standby_list"]?.GetValue<bool>() ?? true;
        bool modified = args["flush_modified_list"]?.GetValue<bool>() ?? false;
        bool fileCache = args["trim_file_cache"]?.GetValue<bool>() ?? true;
        var res = await RamCleanerService.Instance.CleanMemoryDirectAsync(workingSets, standby, modified, fileCache);
        return (res.Ok, res.Summary);
    }

    private static async Task<(bool, string)> ToolAdbManageAsync(JsonObject args)
    {
        string action = (args["action"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant();
        string endpoint = (args["endpoint"]?.GetValue<string>() ?? "127.0.0.1:5555").Trim();
        string packageName = (args["package_name"]?.GetValue<string>() ?? "").Trim();

        var emus = await AdbBridgeService.Instance.DiscoverEmulatorsAsync();
        string? adbExe = AdbBridgeService.FindAnyAdbExe(emus);

        if (action == "enable_adb_config")
        {
            var target = emus.FirstOrDefault(e => e.Endpoint.Equals(endpoint, StringComparison.OrdinalIgnoreCase) ||
                                                  e.EngineName.Contains(endpoint, StringComparison.OrdinalIgnoreCase))
                         ?? emus.FirstOrDefault();
            if (target is null) return (false, "No BlueStacks or MSI App Player installation found.");
            return AdbBridgeService.Instance.EnableAdbConfDirect(target);
        }

        if (string.IsNullOrWhiteSpace(adbExe))
            return (false, "HD-Adb.exe or adb.exe was not found on this system.");

        if (action == "connect")
        {
            var (ok, _, msg) = await AdbBridgeService.Instance.ConnectAsync(adbExe, endpoint);
            return (ok, msg);
        }

        if (action == "trim_caches")
            return await AdbBridgeService.Instance.TrimAndroidCachesDirectAsync(adbExe, endpoint);

        if (action is "uninstall" or "disable" or "enable" or "force_stop")
            return await AdbBridgeService.Instance.RemoveOrModifyPackageDirectAsync(adbExe, endpoint, packageName, action);

        return (false, $"Unsupported emulator ADB action: {action}");
    }

    private static async Task<(bool, string)> ToolSetMsiModeAsync(JsonObject args)
    {
        string filter = args["device_filter"]?.GetValue<string>() ?? "";
        bool enableMsi = args["enable_msi"]?.GetValue<bool>() ?? true;
        string prio = (args["priority"]?.GetValue<string>() ?? "normal").ToLowerInvariant();
        int prioIdx = prio switch { "high" => 3, "low" => 1, "default" => 0, _ => 2 };

        var devs = await Task.Run(HardwareInterruptService.ScanGpuAndNetworkDevices);
        var match = string.IsNullOrWhiteSpace(filter)
            ? devs.FirstOrDefault()
            : devs.FirstOrDefault(d => d.DeviceName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                       d.Category.Contains(filter, StringComparison.OrdinalIgnoreCase));
        if (match is null) return (false, $"No PCI GPU/Network MSI device matching '{filter}'.");
        return await HardwareInterruptService.SetDeviceMsiAsync(match, enableMsi, prioIdx);
    }

    private static (bool, string) ToolSetForegroundBoost(JsonObject args)
    {
        bool enable = args["enabled"]?.GetValue<bool>() ?? true;
        SettingsService.Instance.Data.ForegroundBoostEnabled = enable;
        SettingsService.Instance.Save();
        ProcessBoosterService.Instance.Reconfigure();
        return (true, enable ? "Foreground Process Priority Booster enabled (AboveNormal focus)." : "Foreground Process Priority Booster disabled.");
    }

    private static async Task<(bool, string)> ToolCreateRestorePointAsync(JsonObject args)
    {
        string desc = (args["description"]?.GetValue<string>() ?? "Amber AI checkpoint").Replace("'", "");
        var (code, _, err) = await ProcessRunner.PowerShellAsync(
            $"Checkpoint-Computer -Description '{desc}' -RestorePointType MODIFY_SETTINGS", 120000);
        return (code == 0, code == 0 ? $"Created restore point '{desc}'." : err.Trim());
    }

    private static async Task<(bool, string)> ToolRunPowerShellAsync(JsonObject args)
    {
        string script = args["script"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(script)) return (false, "Empty script.");
        if (SafetyPolicy.FindProtectedMention(script) is string blocked)
            return (false, $"Blocked: script references protected component '{blocked}'.");
        var (code, o, err) = await ProcessRunner.PowerShellAsync(script);
        string combined = (o + "\n" + err).Trim();
        return (code == 0, string.IsNullOrWhiteSpace(combined) ? $"Exited with code {code}." : combined);
    }

    // ----- Shared Tool Schema Builders (OpenAI + Gemini) -----
    private static JsonArray BuildOpenAiTools()
    {
        var decls = BuildToolDeclarations(upperTypes: false);
        var arr = new JsonArray();
        foreach (var d in decls)
        {
            arr.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = JsonNode.Parse(d!.ToJsonString())
            });
        }
        return arr;
    }

    private static JsonArray BuildToolDeclarations(bool upperTypes)
    {
        string T(string lower) => upperTypes ? lower.ToUpperInvariant() : lower;
        JsonObject P(string lowerType, string desc) => new() { ["type"] = T(lowerType), ["description"] = desc };
        JsonObject D(string name, string desc, JsonObject props, string[]? req = null)
        {
            var schema = new JsonObject { ["type"] = T("object"), ["properties"] = props };
            if (req is { Length: > 0 })
            {
                var r = new JsonArray();
                foreach (var x in req) r.Add(x);
                schema["required"] = r;
            }
            return new JsonObject { ["name"] = name, ["description"] = desc, ["parameters"] = schema };
        }

        return new JsonArray
        {
            D("get_system_telemetry", "Read live CPU/GPU/RAM/Disk telemetry, temperatures, clocks, SMART status, and active power plan.", new JsonObject()),
            D("list_services", "List Windows services with running state, startup type, and anticheat protection status.", new JsonObject
            {
                ["filter"] = P("string", "Optional substring filter on service name or display name."),
                ["running_only"] = P("boolean", "If true, return only currently running services.")
            }),
            D("list_startup_apps", "List Windows Run registry startup entries and their enabled/disabled state.", new JsonObject()),
            D("get_network_status", "Read ping latency to 1.1.1.1 and current Nagle, Interrupt Moderation, DNS Cache, and QoS Gaming states.", new JsonObject()),
            D("get_storage_status", "Read disk usage and reclaimable cache sizes.", new JsonObject()),
            D("list_restore_points", "List existing Windows System Restore points.", new JsonObject()),
            D("get_system_tweaks_status", "Read DPI, RAM, MarkC 1:1 mouse curve, GPU HAGS/GameMode/Windowed/MPO/HVCI, BCDEdit timer check, scheduler, memory/NTFS, privacy/telemetry, and NVIDIA telemetry states.", new JsonObject()),
            D("get_memory_status", "Read physical RAM allocation, system cache, commit, kernel memory, and top active memory processes.", new JsonObject()),
            D("get_hardware_msi", "Scan PCI GPU and Network controllers to inspect MSI Mode interrupt and DevicePriority status.", new JsonObject()),
            D("check_windows_health", "Verify Windows component store integrity via DISM /Online /Cleanup-Image /CheckHealth.", new JsonObject()),
            D("adb_list_emulators", "Discover BlueStacks 5 and MSI App Player instances, bluestacks.conf ADB settings, connected ADB devices, and installed Android packages.", new JsonObject
            {
                ["endpoint"] = P("string", "Optional ADB serial/endpoint (e.g. 127.0.0.1:5555)."),
                ["include_packages"] = P("boolean", "If true and connected, also list installed Android apps/bloatware.")
            }),
            D("set_power_plan", "Switch the active Windows power plan.", new JsonObject
            {
                ["plan"] = P("string", "One of: ultimate, high, balanced, powersaver"),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "plan" }),
            D("set_cpu_power_setting", "Adjust CPU core parking, boost mode, PCIe ASPM, idle states, or timer resolution.", new JsonObject
            {
                ["setting"] = P("string", "One of: core_parking_min, boost_mode, pcie_aspm, idle_disable, timer_resolution_ms"),
                ["value"] = P("string", "Value: 0-100 for core_parking_min; aggressive/efficient_aggressive/disabled for boost_mode; off/moderate/maximum for pcie_aspm; true/false for idle_disable; 0.5/1.0/default for timer_resolution_ms"),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "setting", "value" }),
            D("set_system_tweak", "Apply or revert reversible Windows input, GPU pipeline, HVCI, scheduler, memory, NTFS, privacy/telemetry, or BCDEdit timer tweaks.", new JsonObject
            {
                ["tweak"] = P("string", "One of: markc_1to1, keyboard_response, desktop_response, disable_gamedvr, disable_global_fso, priority_separation, disable_energy_telemetry, disable_fast_startup, disable_hibernation, disable_ntfs_8dot3, ensure_trim, disable_paging_executive, disable_memory_compression, disable_background_uwp, disable_consumer_ads, hags, game_mode, windowed_opt, disable_mpo, disable_hvci, disable_telemetry, disable_search_bloat, disable_nv_telemetry, reset_bcd_timers"),
                ["value"] = P("string", "true/false to apply/revert boolean tweaks (or true for ensure_trim / reset_bcd_timers), or 02/26/28 for priority_separation."),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "tweak", "value" }),
            D("manage_service", "Start, stop, set manual, disable, or restore a non-protected Windows service.", new JsonObject
            {
                ["service_name"] = P("string", "Exact Windows service name."),
                ["action"] = P("string", "One of: start, stop, manual, disable, restore"),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "service_name", "action" }),
            D("set_network_tweak", "Enable or revert TCP/IP, RSC, and adapter latency/power tweaks.", new JsonObject
            {
                ["tweak"] = P("string", "One of: nagle, interrupt_moderation, dns_cache, qos_gaming, qos_bw, low_latency, smb_throttle, tcp_rsc, nic_eee"),
                ["enabled"] = P("boolean", "True to enable tweak, false to restore default."),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "tweak", "enabled" }),
            D("set_dns_servers", "Configure DNS servers on active adapters or reset to DHCP.", new JsonObject
            {
                ["provider"] = P("string", "One of: cloudflare, google, quad9, dhcp"),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "provider" }),
            D("clean_storage_targets", "Delete safe temporary/cache files from specified target IDs.", new JsonObject
            {
                ["target_ids"] = new JsonObject { ["type"] = T("array"), ["items"] = new JsonObject { ["type"] = T("string") }, ["description"] = "Subset of: d3d, temp, wu, browser" },
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "target_ids" }),
            D("clean_ram", "Trim non-protected process working sets and purge Windows Standby List / Modified List / System File Cache.", new JsonObject
            {
                ["trim_working_sets"] = P("boolean", "Trim user/system working sets (skips protected anticheat/OS processes)."),
                ["purge_standby_list"] = P("boolean", "Purge Windows Standby List (requires Admin)."),
                ["flush_modified_list"] = P("boolean", "Flush Modified Page List (requires Admin)."),
                ["trim_file_cache"] = P("boolean", "Trim System File Cache working set (requires Admin)."),
                ["reason"] = P("string", "Brief explanation for the user.")
            }),
            D("adb_manage_emulator", "Connect BlueStacks/MSI App Player via ADB, enable ADB in bluestacks.conf, trim Android caches, or uninstall/disable/enable/stop an emulator package.", new JsonObject
            {
                ["action"] = P("string", "One of: enable_adb_config, connect, trim_caches, uninstall, disable, enable, force_stop"),
                ["endpoint"] = P("string", "ADB endpoint or port (e.g. 127.0.0.1:5555) or emulator name for enable_adb_config."),
                ["package_name"] = P("string", "Android package name (required for uninstall, disable, enable, force_stop)."),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "action" }),
            D("set_msi_mode", "Configure MSI Mode interrupt and priority (default/low/normal/high) for a PCI GPU or Network device.", new JsonObject
            {
                ["device_filter"] = P("string", "Device name or category substring (e.g. 'GPU', 'RTX', 'Realtek', 'Network')."),
                ["enable_msi"] = P("boolean", "True to enable Message Signaled Interrupts."),
                ["priority"] = P("string", "One of: default, low, normal, high"),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "device_filter", "enable_msi" }),
            D("set_foreground_boost", "Enable or disable Process Lasso style dynamic AboveNormal priority boosting for the active foreground app.", new JsonObject
            {
                ["enabled"] = P("boolean", "True to enable automatic foreground boosting."),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "enabled" }),
            D("create_restore_point", "Create a Windows System Restore checkpoint.", new JsonObject
            {
                ["description"] = P("string", "Checkpoint description."),
                ["reason"] = P("string", "Brief explanation for the user.")
            }),
            D("run_powershell", "Execute a custom PowerShell command (never targeting protected anticheat components).", new JsonObject
            {
                ["script"] = P("string", "PowerShell command to execute."),
                ["reason"] = P("string", "Brief explanation for the user.")
            }, new[] { "script", "reason" })
        };
    }
}
