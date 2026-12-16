using System.Text.Json.Nodes;

namespace SslWebConsole.Services;

/// <summary>NicSRS 上的一張訂單：當初申請的主網域、訂單編號、狀態、到期日。</summary>
public sealed record NicSrsSubscription(string CommonName, string? CertId, string Status, DateTime? EndDate);

/// <summary>查詢結果。Subscriptions 每種寫法（有／沒有 www）最多一張。</summary>
public sealed record OriginalDomainLookup(string Input, List<NicSrsSubscription> Subscriptions, string? Error = null)
{
    /// <summary>跟輸入的寫法完全相同的那張。</summary>
    public NicSrsSubscription? Same => Subscriptions.FirstOrDefault(s => string.Equals(s.CommonName, Input.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>另一種寫法的那張（輸入沒有 www 就是有 www 的，反過來也是）。</summary>
    public NicSrsSubscription? Other => Subscriptions.FirstOrDefault(s => !string.Equals(s.CommonName, Input.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// 查一個網域當初在 NicSRS 是用有 www 還是沒有 www 申請的。重簽（/ssl/replace）的 CSR
/// 主網域要跟原訂單相同，所以步驟1 用它提醒改名，步驟3 重簽前用它找 certId 並擋下不一致的。
/// </summary>
public sealed class NicSrsDomainLookupService
{
    private static readonly string[] IssuedStatuses = ["COMPLETE", "REISSUED", "RENEWED"];

    private readonly NicSrsApiClient _api;

    public NicSrsDomainLookupService(NicSrsApiClient api) => _api = api;

    public async Task<OriginalDomainLookup> LookupAsync(string commonName)
    {
        var items = new List<JsonNode>();
        string? apiError = null;
        foreach (var name in Variants(commonName))
        {
            var res = await _api.CallAsync("/ssl/list", new Dictionary<string, string> { ["domainName"] = name });
            // 有一邊沒查到就下結論，可能把其實有訂單的寫法說成沒有，所以整筆當作查詢失敗
            if (res is null) return new OriginalDomainLookup(commonName, [], "NicSRS 沒有回應");
            if ((int?)res["code"] != 1)
            {
                apiError = PlaceOrderService.FormatApiError(res);
                continue;
            }
            items.AddRange(PlaceOrderService.NormalizeToList(res["data"]));
        }

        var subscriptions = Pick(items, commonName, DateTime.Today);
        return new OriginalDomainLookup(commonName, subscriptions, subscriptions.Count == 0 ? apiError : null);
    }

    /// <summary>只差在有沒有 www. 的同一個網域。</summary>
    public static bool IsSameSite(string a, string b) =>
        string.Equals(Bare(a), Bare(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// /ssl/list 是模糊搜尋，只留主網域是這兩種寫法之一的訂單。有使用中（已簽發未到期）或處理中的，
    /// 就不看到期、取消的舊訂單；都沒有才拿舊訂單當參考。同一種寫法有好幾張時，已簽發的優先、再挑到期日最晚的。
    /// </summary>
    public static List<NicSrsSubscription> Pick(IEnumerable<JsonNode> items, string commonName, DateTime today)
    {
        var variants = Variants(commonName);
        var all = items
            .Select(i => new NicSrsSubscription(
                Text(i["commonName"]).ToLowerInvariant(),
                Text(i["certId"]) is { Length: > 0 } id ? id : null,
                Text(i["status"]),
                DateTime.TryParse(Text(i["endDate"]), out var end) ? end : null))
            .Where(s => variants.Contains(s.CommonName))
            .ToList();

        var active = all.Where(s => IsIssued(s) && !(s.EndDate < today) || s.Status == "PENDING").ToList();
        return (active.Count > 0 ? active : all)
            .OrderByDescending(IsIssued)
            .ThenByDescending(s => s.EndDate ?? DateTime.MinValue)
            .DistinctBy(s => s.CommonName)
            .ToList();
    }

    private static bool IsIssued(NicSrsSubscription s) => IssuedStatuses.Contains(s.Status);

    private static string[] Variants(string commonName)
    {
        var bare = Bare(commonName);
        return bare.StartsWith('*') ? [bare] : [bare, $"www.{bare}"];
    }

    private static string Bare(string commonName)
    {
        var name = commonName.Trim().ToLowerInvariant();
        return name.StartsWith("www.") ? name[4..] : name;
    }

    private static string Text(JsonNode? node) => node is JsonValue ? node.ToString().Trim() : "";
}
