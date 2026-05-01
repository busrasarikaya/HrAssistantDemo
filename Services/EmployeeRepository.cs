using System.Globalization;
using CsvHelper;
using CsvHelper.Configuration;
using HrAssistantDemo.Models;

namespace HrAssistantDemo.Services;

/// <summary>
/// Loads employee data from CSV and exposes query methods.
/// </summary>
public class EmployeeRepository
{
    private readonly IReadOnlyList<Employee> _employees;

    // Lookup Sets Derived from CSV Data
    // Used by HrChatService during the retrieval phase for filtering and matching.

    /// <summary>
    /// All unique department names found in the CSV.
    /// </summary>
    public IReadOnlySet<string> KnownDepartments { get; }

    /// <summary>
    /// All unique office locations found in the CSV.
    /// </summary>
    public IReadOnlySet<string> KnownLocations { get; }

    /// <summary>
    /// All unique manager names found in the CSV (blank values excluded).
    /// </summary>
    public IReadOnlySet<string> KnownManagers { get; }

    /// <summary>
    /// All unique seniority levels found in the CSV (Junior, Mid, Senior, Lead).
    /// </summary>
    public IReadOnlySet<string> KnownSeniorities { get; }

    /// <summary>
    /// All unique job titles found in the CSV.
    /// </summary>
    public IReadOnlySet<string> KnownTitles { get; }

    /// <summary>
    /// Individual skill tokens parsed from every employee's Skills field.
    /// </summary>
    public IReadOnlySet<string> KnownSkillTokens { get; }

    public EmployeeRepository(IWebHostEnvironment env, ILogger<EmployeeRepository> logger)
    {
        var csvPath = Path.Combine(env.WebRootPath, "data", "Employees.csv");

        if (!File.Exists(csvPath))
        {
            csvPath = Path.Combine(env.ContentRootPath, "wwwroot", "data", "Employees.csv");
        }

        if (!File.Exists(csvPath))
        {
            logger.LogWarning("Employees.csv not found at {Path}", csvPath);
            _employees = Array.Empty<Employee>();
            KnownDepartments = new HashSet<string>();
            KnownLocations = new HashSet<string>();
            KnownManagers = new HashSet<string>();
            KnownSeniorities = new HashSet<string>();
            KnownTitles = new HashSet<string>();
            KnownSkillTokens = new HashSet<string>();
            return;
        }

        using var stream = File.OpenRead(csvPath);
        using var reader = new StreamReader(stream);
        
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            MissingFieldFound = null,
            HeaderValidated = null,
            BadDataFound = null,
            TrimOptions = TrimOptions.Trim
        };

        using var csv = new CsvReader(reader, config);
        csv.Context.RegisterClassMap<EmployeeMap>();
        _employees = csv.GetRecords<Employee>().ToList();

        logger.LogInformation("{Count} employees loaded.", _employees.Count);

        KnownDepartments = BuildSet(_employees.Select(e => e.Department));
        KnownLocations = BuildSet(_employees.Select(e => e.Location));
        KnownManagers = BuildSet(_employees.Select(e => e.Manager).Where(m => !string.IsNullOrWhiteSpace(m)));
        KnownSeniorities = BuildSet(_employees.Select(e => e.Seniority));
        KnownTitles = BuildSet(_employees.Select(e => e.Title));
        KnownSkillTokens = BuildSet(_employees.SelectMany(e => e.Skills.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
    }

    /// <summary>
    /// Builds a case-insensitive HashSet, skipping null or whitespace-only values.
    /// </summary>
    private static IReadOnlySet<string> BuildSet(IEnumerable<string> src) => new HashSet<string>(src.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.CurrentCultureIgnoreCase);

    //Basic Accessors

    /// <summary>Returns the full employee list.</summary>
    public IReadOnlyList<Employee> GetAll() => _employees;

    /// <summary>Returns the total number of employees.</summary>
    public int Count() => _employees.Count;

    /// <summary>
    /// Returns employees whose FullName contains the given substring.
    /// Uses Turkish-aware case-insensitive search.
    /// </summary>
    public IReadOnlyList<Employee> FindByName(string namePart)
    {
        if (string.IsNullOrWhiteSpace(namePart)) return Array.Empty<Employee>();

        var cmp = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
        return _employees.Where(e => cmp.IndexOf(e.FullName, namePart, CompareOptions.IgnoreCase) >= 0).ToList();
    }

    // Multi-Field Filter

    /// <summary>
    /// Returns employees that satisfy all specified criteria.
    /// Parameters passed as null are excluded from the filter.
    /// </summary>
    public IReadOnlyList<Employee> Filter(
        string? department = null,
        string? location = null,
        string? manager = null,
        string? seniority = null,
        string? titleContains = null,
        string? skillContains = null)
    {
        var query = _employees.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(department))
            query = query.Where(e => e.Department.Equals(department, StringComparison.CurrentCultureIgnoreCase));

        if (!string.IsNullOrWhiteSpace(location))
            query = query.Where(e => e.Location.Equals(location, StringComparison.CurrentCultureIgnoreCase));

        if (!string.IsNullOrWhiteSpace(manager))
            query = query.Where(e => e.Manager.Equals(manager, StringComparison.CurrentCultureIgnoreCase));

        if (!string.IsNullOrWhiteSpace(seniority))
            query = query.Where(e => e.Seniority.Equals(seniority, StringComparison.CurrentCultureIgnoreCase));

        if (!string.IsNullOrWhiteSpace(titleContains))
            query = query.Where(e => e.Title.Contains(titleContains, StringComparison.CurrentCultureIgnoreCase));

        if (!string.IsNullOrWhiteSpace(skillContains))
            query = query.Where(e => e.Skills.Contains(skillContains, StringComparison.CurrentCultureIgnoreCase));

        return query.ToList();
    }

    // Lexical Relevance Scoring

    /// <summary>
    /// Scores each employee against the query lexically and returns the top-K results.
    /// </summary>
    public IReadOnlyList<(Employee Employee, int Score)> RankByRelevance(string query, int topK = 20)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<(Employee, int)>();
        }

        var tokens = Tokenize(query);
        return _employees.Select(e => (Employee: e, Score: ScoreEmployee(tokens, query, e)))
                         .Where(x => x.Score > 0)
                         .OrderByDescending(x => x.Score)
                         .ThenBy(x => x.Employee.EmployeeId)
                         .Take(topK).ToList();
    }

    private static int ScoreEmployee(IReadOnlyList<string> tokens, string rawQuery, Employee e)
    {
        var score = 0;

        if (rawQuery.Contains(e.EmployeeId, StringComparison.OrdinalIgnoreCase))  score += 20;
        if (rawQuery.Contains(e.FullName,   StringComparison.CurrentCultureIgnoreCase)) score += 15;

        foreach (var t in tokens)
        {
            if (t.Length < 2) continue;
            if (e.FullName    .Contains(t, StringComparison.CurrentCultureIgnoreCase)) score += 5;
            if (e.Department  .Contains(t, StringComparison.CurrentCultureIgnoreCase)) score += 4;
            if (e.Title       .Contains(t, StringComparison.CurrentCultureIgnoreCase)) score += 4;
            if (e.Manager     .Contains(t, StringComparison.CurrentCultureIgnoreCase)) score += 4;
            if (e.Location    .Contains(t, StringComparison.CurrentCultureIgnoreCase)) score += 3;
            if (e.Skills      .Contains(t, StringComparison.CurrentCultureIgnoreCase)) score += 3;
            if (e.Seniority   .Contains(t, StringComparison.CurrentCultureIgnoreCase)) score += 2;
        }

        return score;
    }

    // Aggregate Queries

    /// <summary>
    /// Returns employee count per department, ordered descending.
    /// </summary>
    public IDictionary<string, int> CountByDepartment() => _employees.GroupBy(e => e.Department)
                                                                     .OrderByDescending(g => g.Count())
                                                                     .ToDictionary(g => g.Key, g => g.Count());

    /// <summary>
    /// Returns employee count per seniority level, ordered descending.
    /// </summary>
    public IDictionary<string, int> CountBySeniority() => _employees.GroupBy(e => e.Seniority)
                                                                    .OrderByDescending(g => g.Count())
                                                                    .ToDictionary(g => g.Key, g => g.Count());

    /// <summary>
    /// Returns employee count per location, ordered descending.
    /// </summary>
    public IDictionary<string, int> CountByLocation() => _employees.GroupBy(e => e.Location)
                                                                   .OrderByDescending(g => g.Count())
                                                                   .ToDictionary(g => g.Key, g => g.Count());

    // Tokenizer

    /// <summary>
    /// Splits text on whitespace and punctuation characters.
    /// Shared by HrChatService and the scoring methods.
    /// </summary>
    public static IReadOnlyList<string> Tokenize(string text) => text.Split([' ', '\t', '\r', '\n', ',', ';', '.', ':', '?', '!', '(', ')', '[', ']', '{', '}', '-', '_', '\'', '"'],
                                                                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(t => t.Length >= 2).ToList();

    // CSV Mapping

    private class EmployeeMap : ClassMap<Employee>
    {
        public EmployeeMap()    
        {
            Map(m => m.EmployeeId).Name("EmployeeId");
            Map(m => m.FullName)  .Name("FullName");
            Map(m => m.Department).Name("Department");
            Map(m => m.Title)     .Name("Title");
            Map(m => m.Location)  .Name("Location");
            Map(m => m.Manager)   .Name("Manager");
            Map(m => m.Seniority) .Name("Seniority");
            Map(m => m.Skills)    .Name("Skills");
            Map(m => m.HireDate)  .Name("HireDate").Convert(args =>
            {
                var raw = args.Row.GetField("HireDate");
                return DateOnly.ParseExact(raw!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            });
        }
    }
}