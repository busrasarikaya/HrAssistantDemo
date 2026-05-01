namespace HrAssistantDemo.Models;

/// <summary>
/// The full result of a retrieval pass, aggregate stats plus the matched employee subset
/// that will be injected into the LLM context block.
/// </summary>
public record RetrievedContext(
    int TotalEmployeeCount,
    int MatchedCount,
    IReadOnlyList<RetrievedEmployee> TopMatches,
    string RetrievalSummary
);

/// <summary>
/// A lightweight, UI-friendly projection of an <see cref="Employee"/>.
/// </summary>
public record RetrievedEmployee(
    string EmployeeId,
    string FullName,
    string Department,
    string Title,
    string Location,
    string Manager,
    string Seniority,
    string Skills,
    string HireDate
);