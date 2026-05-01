namespace HrAssistantDemo.Models;

/// <summary>
/// Represents a single employee record loaded from the CSV data source.
/// Properties are init-only, mutations after construction are not permitted.
/// </summary>
public class Employee
{
    public string EmployeeId { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;
    public string Manager { get; init; } = string.Empty;
    public string Seniority { get; init; } = string.Empty;
    public string Skills { get; init; } = string.Empty;
    public DateOnly HireDate { get; init; }
}