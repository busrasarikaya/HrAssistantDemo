using System.Globalization;
using System.Text;
using HrAssistantDemo.Models;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace HrAssistantDemo.Services;

/// <summary>
/// RAG pipeline orchestrator.
/// Retrieves relevant employees first; if a deterministic answer is possible, returns immediately
/// without calling the LLM. Otherwise injects context and forwards to Ollama.
/// </summary>
public class HrChatService
{
    private readonly Kernel _kernel;
    private readonly EmployeeRepository _repo;
    private readonly HrAssistantOptions _opt;
    private readonly OllamaOptions _ollama;
    private readonly ILogger<HrChatService> _logger;

    // Used for consistent case-insensitive comparisons.
    private static readonly CultureInfo TrCulture = CultureInfo.GetCultureInfo("tr-TR");

    // Keywords that identify listing or counting queries.
    private static readonly string[] ListKeywords = ["listele", "kimler", "göster", "hepsi", "tüm", "bütün", "kaç"];

    // Turkish stop-words to ignore during name candidate extraction.
    private static readonly HashSet<string> Stopwords = new(StringComparer.CurrentCultureIgnoreCase)
    {
        "kim", "kaç", "kişi", "hangi", "nedir", "nerede", "nasıl",
        "bağlı", "çalışan", "çalışıyor", "departman", "lokasyon",
        "yönetici", "listele", "göster", "getir", "sayısı",
        "vardır", "bulun", "tüm", "hepsi", "bütün", "için",
        "ile", "veya", "değil", "gibi", "olan", "en", "son"
    };

    public HrChatService(Kernel kernel, EmployeeRepository repo, IOptions<HrAssistantOptions> opt, IOptions<OllamaOptions> ollama, ILogger<HrChatService> logger)
    {
        _kernel = kernel;
        _repo   = repo;
        _opt    = opt.Value;
        _ollama = ollama.Value;
        _logger = logger;
    }

    /// <summary>
    /// Creates a new chat history and injects the system prompt.
    /// Called every time the user clicks "New Chat".
    /// </summary>
    public ChatHistory CreateNewChat()
    {
        var history = new ChatHistory();
        history.AddSystemMessage(_opt.SystemPrompt);
        return history;
    }

    /// <summary>
    /// Response object returned by the service.
    /// IsDeterministic = true means the answer was produced without an LLM call.
    /// </summary>
    public sealed record HrChatResult(string Reply, RetrievedContext Retrieved, bool IsDeterministic = false);

    /// <summary>
    /// Produces a reply for the given user message.
    /// </summary>
    public async Task<HrChatResult> GetReplyAsync(ChatHistory history, string userMessage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userMessage))
        {
            return new HrChatResult("Bir soru yazar mısın?", EmptyContext());
        }

        var retrieved = Retrieve(userMessage);

        // Return immediately if a deterministic answer is available.
        var deterministic = TryAnswerDeterministic(userMessage, retrieved);
        if (deterministic is not null)
        {
            history.AddUserMessage(userMessage);
            history.AddAssistantMessage(deterministic);
            return new HrChatResult(deterministic, retrieved, IsDeterministic: true);
        }

        // LLM call: inject the retrieved context as an ephemeral system message.
        history.AddSystemMessage(BuildContextBlock(retrieved));
        history.AddUserMessage(userMessage);

        var settings = new PromptExecutionSettings
        {
            ExtensionData = new Dictionary<string, object>
            {
                ["max_tokens"] = _opt.MaxTokens,
                ["temperature"] = _opt.Temperature,
                ["top_p"] = _opt.TopP
            }
        };

        string reply;

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(_ollama.TimeoutSeconds));

            var chat   = _kernel.GetRequiredService<IChatCompletionService>();
            var result = await chat.GetChatMessageContentAsync(history, settings, _kernel, cts.Token);

            reply = string.IsNullOrWhiteSpace(result.Content)
                ? "Model boş yanıt döndürdü."
                : result.Content;
        }
        catch (OperationCanceledException)
        {
            reply = $"Model {_ollama.TimeoutSeconds} saniye içinde yanıt vermedi.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "LLM call failed.");
            reply = $"Hata: {ex.Message}";
        }
        finally
        {
            // Clean up the ephemeral context message so it does not leak into the next query.
            RemoveEphemeralContext(history);
        }

        history.AddAssistantMessage(reply);
        TrimHistory(history);

        return new HrChatResult(reply, retrieved);
    }

    // Retrieval

    /// <summary>
    /// Finds employees most relevant to the query.
    /// Strategy priority: Name match → Structural filters → Lexical score → Fallback.
    /// For subordinate queries ("bağlı"), the manager's full team is injected without a topK cap.
    /// </summary>
    private RetrievedContext Retrieve(string query)
    {
        var isListQuery = ContainsAny(query, ListKeywords);
        var topK = isListQuery ? Math.Min(_opt.TopK, 20) : Math.Min(_opt.TopK, 15);
        var isSubordinateQ = ContainsCI(query, "bağlı");

        // Strategy 1: exact name match
        var nameHits = _repo.FindByName(ExtractNameCandidate(query));
        var hasName = nameHits.Count > 0;

        // Skip when a name match exists to avoid conflicts.
        string? dept = null, loc = null, mgr = null, sen = null, skill = null, title = null;
        if (!hasName)
        {
            dept = MatchFromSet(query, _repo.KnownDepartments);
            loc = MatchFromSet(query, _repo.KnownLocations);
            mgr = MatchFromSet(query, _repo.KnownManagers);
            sen = MatchFromSet(query, _repo.KnownSeniorities);
            skill = MatchSkill(query, _repo.KnownSkillTokens);
            title = MatchFromSet(query, _repo.KnownTitles);
        }

        _logger.LogDebug("Retrieval - Dept:{D} Loc:{L} Mgr:{M} Sen:{S} Skill:{Sk} Title:{T}", dept, loc, mgr, sen, skill, title);

        var hasFilter = dept != null || loc != null || mgr != null || sen  != null || skill != null || title != null;

        var filtered = hasFilter
            ? _repo.Filter(dept, loc, mgr, sen, title, skill)
            : Array.Empty<Employee>();

        // Lexical scoring
        var scored = _repo.RankByRelevance(query, topK * 2)
                          .Select(x => x.Employee)
                          .ToList();

        // Merge
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<Employee>();

        void AddRange(IEnumerable<Employee> src)
        {
            merged.AddRange(from e in src
                            where seen.Add(e.EmployeeId)
                            select e);
        }

        // Exclude the manager from the list when handling a subordinate query.
        var managerName = (isSubordinateQ && hasName) ? nameHits[0].FullName : null;

        AddRange(nameHits.Where(e => !hasFilter && !EqualsCI(e.FullName, managerName)));
        AddRange(filtered);

        if (isSubordinateQ && hasName)
        {
            // Inject the manager's full team without applying the topK cap.
            var subordinates = _repo.Filter(manager: nameHits[0].FullName).Where(e => !EqualsCI(e.FullName, nameHits[0].FullName));
            AddRange(subordinates);
        }
        else if (!hasFilter && !hasName)
        {
            AddRange(scored);
        }

        // Fallback: if no strategy produced results, return the first topK rows.
        if (merged.Count == 0)
            AddRange(_repo.GetAll().Take(topK));

        var matchedCount = hasFilter ? filtered.Count
                         : hasName   ? nameHits.Count
                         : merged.Count;

        var topMatches = (isSubordinateQ ? merged : merged.Take(topK))
            .Select(e => new RetrievedEmployee(
                e.EmployeeId, e.FullName, e.Department, e.Title,
                e.Location, e.Manager, e.Seniority, e.Skills,
                e.HireDate.ToString("yyyy-MM-dd")))
            .ToList();

        // Human-readable summary shown in the UI
        var filterParts = new List<string>();
        if (dept != null) filterParts.Add($"Departman: {dept}");
        if (loc != null) filterParts.Add($"Lokasyon: {loc}");
        if (mgr != null) filterParts.Add($"Yönetici: {mgr}");
        if (sen != null) filterParts.Add($"Kıdem: {sen}");
        if (skill != null) filterParts.Add($"Skill: {skill}");
        if (title != null) filterParts.Add($"Ünvan: {title}");
        if (hasName) filterParts.Add("İsim eşleşmesi");
        var summary = filterParts.Count > 0 ? string.Join(", ", filterParts) : "Skor bazlı";

        return new RetrievedContext(TotalEmployeeCount: _repo.Count(), MatchedCount: matchedCount, TopMatches: topMatches, RetrievalSummary: summary);
    }

    // LLM Context Block

    /// <summary>
    /// Builds the ephemeral context block injected into the LLM prompt.
    /// Contains aggregate statistics, matched employees, and instruction notes.
    /// Removed from chat history after each LLM call.
    /// </summary>
    private string BuildContextBlock(RetrievedContext ctx)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## CONTEXT");

        var deptStats = string.Join(", ", _repo.CountByDepartment().Select(kv => $"{kv.Key}:{kv.Value}"));
        var senStats  = string.Join(", ", _repo.CountBySeniority().Select(kv => $"{kv.Key}:{kv.Value}"));
        var locStats  = string.Join(", ", _repo.CountByLocation().Select(kv => $"{kv.Key}:{kv.Value}"));

        sb.AppendLine($"Toplam: {ctx.TotalEmployeeCount} | Departman: {deptStats} | Kıdem: {senStats} | Şehir: {locStats}");
        sb.AppendLine($"Eşleşen {ctx.TopMatches.Count} çalışan (ID|Ad|Dept|Ünvan|Şehir|Yönetici|Kıdem|Skills):");

        foreach (var e in ctx.TopMatches)
            sb.AppendLine($"{e.EmployeeId}|{e.FullName}|{e.Department}|{e.Title}|{e.Location}|{e.Manager}|{e.Seniority}|{e.Skills}");

        sb.AppendLine("Sadece bu veriye dayan. Uydurma bilgi verme.");
        sb.AppendLine("Yönetici ilişkisini 'X'e bağlı çalışanlar' şeklinde ifade et.");

        return sb.ToString();
    }

    // Deterministic Answers

    /// <summary>
    /// Handles query patterns that can be answered with certainty without the LLM.
    /// Covers counting, listing, date-based, and seniority-distribution queries.
    /// Returns null when no deterministic answer is possible, caller routes to LLM.
    /// </summary>
    private string? TryAnswerDeterministic(string userMessage, RetrievedContext retrieved)
    {
        var q = userMessage.ToLower(TrCulture);

        // Oldest / newest employee
        if (ContainsAny(q, ["en eski", "en uzun", "ilk işe"]))
        {
            var emp = _repo.GetAll().OrderBy(e => e.HireDate).First();
            return $"En uzun süredir şirkette çalışan kişi {emp.FullName} ({emp.Title}, {emp.Department}). " + $"İşe giriş tarihi: {emp.HireDate:yyyy-MM-dd}";
        }

        if (ContainsAny(q, ["en yeni", "en son işe", "son katılan"]))
        {
            var emp = _repo.GetAll().OrderByDescending(e => e.HireDate).First();
            return $"En son işe alınan kişi {emp.FullName} ({emp.Title}, {emp.Department}). " + $"İşe giriş tarihi: {emp.HireDate:yyyy-MM-dd}";
        }

        // Count query
        if (q.Contains("kaç"))
        {
            return $"Bu kriterlere uyan çalışan sayısı: {retrieved.MatchedCount}";
        }

        // Seniority distribution by department
        if (ContainsAny(q, ["en fazla", "kaç"]) && ContainsAny(q, ["junior", "senior", "mid"]) && q.Contains("departman"))
        {
            var target = q.Contains("junior") ? "Junior"
                       : q.Contains("senior") ? "Senior"
                       : "Mid";

            var byDept = _repo.GetAll().Where(e => EqualsCI(e.Seniority, target))
                                       .GroupBy(e => e.Department)
                                       .OrderByDescending(g => g.Count())
                                       .ToList();

            if (byDept.Count == 0)
            {
                return $"Veri setinde {target} kıdemli çalışan bulunamadı.";
            }

            var top = byDept.First();
            var lines = byDept.Select(g => $"- {g.Key}: {g.Count()} kişi");
            return $"En fazla {target} çalışanı olan departman: {top.Key} ({top.Count()} kişi)\n\n" + string.Join("\n", lines);
        }

        // List subordinates of a manager (analysis questions are forwarded to LLM)
        if (ContainsAny(q, ["listele", "kimler", "göster"]) && q.Contains("bağlı"))
        {
            var nameCandidate = ExtractNameCandidate(userMessage);
            var managerHits = _repo.FindByName(nameCandidate);

            if (managerHits.Count == 0)
            {
                return "Belirtilen yönetici bulunamadı.";
            }

            var mgrName = managerHits[0].FullName;
            var subordinates = _repo.Filter(manager: mgrName)
                                    .Where(e => !EqualsCI(e.FullName, mgrName))
                                    .ToList();

            if (subordinates.Count == 0)
            {
                return $"{mgrName}'a bağlı çalışan bulunamadı.";
            }

            var lines = subordinates.Select(e => $"- {e.FullName} ({e.Title}, {e.Location}, {e.Seniority})");
            return $"{mgrName}'a bağlı toplam {subordinates.Count} kişi:\n" + string.Join("\n", lines);
        }

        // General listing
        if (ContainsAny(q, ["listele", "kimler", "göster", "tüm", "bütün", "hepsi"]))
        {
            if (retrieved.TopMatches.Count == 0)
            {
                return "Bu kriterlere uyan çalışan bulunamadı.";
            }

            var lines = retrieved.TopMatches.Select(e => $"- {e.FullName} ({e.Title}, {e.Location}, {e.Seniority})");
            return $"Toplam {retrieved.TopMatches.Count} kişi:\n" + string.Join("\n", lines);
        }

        return null;
    }

    // Helper Methods

    /// <summary>
    /// Finds the longest substring match in the candidate set for the given query.
    /// Uses Turkish-aware case-insensitive comparison.
    /// </summary>
    private static string? MatchFromSet(string query, IReadOnlySet<string> candidates) => candidates.Where(c => !string.IsNullOrWhiteSpace(c))
                                                                                                    .OrderByDescending(c => c.Length)
                                                                                                    .FirstOrDefault(c => TrCulture.CompareInfo.IndexOf(query, c, CompareOptions.IgnoreCase) >= 0);

    /// <summary>
    /// Matches query tokens against known skill tokens and returns the first hit.
    /// </summary>
    private static string? MatchSkill(string query, IReadOnlySet<string> skills) => EmployeeRepository.Tokenize(query).FirstOrDefault(t => t.Length >= 2 && skills.Contains(t));

    /// <summary>
    /// Extracts the most likely person name from the query.
    /// Applies stop-word filtering and prioritises tokens starting with an uppercase letter.
    /// </summary>
    private static string ExtractNameCandidate(string query) =>
        EmployeeRepository.Tokenize(query).Where(t => t.Length >= 3 && !Stopwords.Contains(t))
                                          .OrderByDescending(t => char.IsUpper(t[0]) ? 1 : 0)
                                          .ThenByDescending(t => t.Length)
                                          .FirstOrDefault() ?? string.Empty;

    /// <summary>
    /// Removes the ephemeral context message from chat history
    /// so it does not affect subsequent queries.
    /// </summary>
    private static void RemoveEphemeralContext(ChatHistory history)
    {
        for (var i = history.Count - 1; i >= 0; i--)
        {
            if (history[i].Role == AuthorRole.System &&
                (history[i].Content?.Contains("## CONTEXT", StringComparison.Ordinal) ?? false))
            {
                history.RemoveAt(i);
                break;
            }
        }
    }

    /// <summary>
    /// Trims chat history to the configured maximum message count.
    /// Drops the oldest user/assistant messages (index 1+); never touches the system prompt.
    /// </summary>
    private static void TrimHistory(ChatHistory history, int max = 30)
    {
        while (history.Count > max) history.RemoveAt(1);
    }

    /// <summary>Returns an empty retrieval context, used when the query is invalid or blank.</summary>
    private static RetrievedContext EmptyContext() => new(0, 0, Array.Empty<RetrievedEmployee>(), "-");

    // String Helpers

    /// <summary>
    /// Returns true if the text contains any of the given keywords.
    /// </summary>
    private static bool ContainsAny(string text, IEnumerable<string> keywords) => keywords.Any(k => text.Contains(k, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>
    /// Case-insensitive equality check. 
    /// </summary>
    private static bool EqualsCI(string? a, string? b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>
    /// Case-insensitive containment check using current culture.
    /// </summary>
    private static bool ContainsCI(string text, string value) => text.Contains(value, StringComparison.CurrentCultureIgnoreCase);
}