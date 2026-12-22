using System.Text.Json;
using Microsoft.JSInterop;

namespace SslWebConsole.Components.Shared;

/// <summary>
/// 「手動 FTP」標記：客戶的 FTP 不開放外部連線，驗證檔和 web.config 由使用者自己放，步驟1的 FTP 驗證
/// 和步驟4的批次都要略過。存在瀏覽器的 localStorage，不進資料庫（使用者的決定）：關掉瀏覽器還在，
/// 但只對這台電腦的這個瀏覽器有效。localStorage 不能用時只在目前頁面有效。
/// 有沒有 www 視為同一個網站（同一組 FTP），步驟1改成原網域後標記不會掉。
/// </summary>
public sealed class ManualFtpMarks
{
    private const string Key = "manualFtpDomains";

    private HashSet<string> _names = new();

    public bool Contains(string? commonName) => _names.Contains(Normalize(commonName));

    /// <summary>只能在互動式渲染之後呼叫（OnAfterRenderAsync 或按鈕事件）。</summary>
    public async Task LoadAsync(IJSRuntime js)
    {
        try
        {
            var json = await js.InvokeAsync<string?>("localStorage.getItem", Key);
            _names = string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<HashSet<string>>(json) ?? new();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException) { }
    }

    public async Task SetAsync(IJSRuntime js, string commonName, bool manual)
    {
        var name = Normalize(commonName);
        if (name.Length == 0) return;

        await LoadAsync(js); // 別的分頁可能也改過，先讀最新的再改，不要整份蓋掉
        if (manual) _names.Add(name);
        else _names.Remove(name);

        try { await js.InvokeVoidAsync("localStorage.setItem", Key, JsonSerializer.Serialize(_names)); }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException) { }
    }

    private static string Normalize(string? commonName)
    {
        var name = (commonName ?? "").Trim().ToLowerInvariant();
        return name.StartsWith("www.", StringComparison.Ordinal) ? name[4..] : name;
    }
}
