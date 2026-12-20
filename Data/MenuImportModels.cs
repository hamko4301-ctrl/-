namespace FeniksBagan.Data;

public enum MenuImportAction
{
    Create,
    Update,
    Skip,
    Error
}

public sealed record MenuImportValues(string Category, string Dish, decimal Price, string Weight);

public sealed record MenuImportExistingValues(string Category, string Dish, decimal Price, string Weight);

public sealed record MenuImportCategorySnapshot(long Id, string Name, bool IsActive);

public sealed record MenuImportDishSnapshot(
    long Id,
    long CategoryId,
    string Category,
    string Name,
    decimal Price,
    string Weight,
    bool IsActive);

public sealed record MenuImportRowPreview(
    int RowNumber,
    MenuImportAction Action,
    MenuImportValues? SourceValues,
    MenuImportValues? NewValues,
    MenuImportExistingValues? ExistingValues,
    string? Error);

public sealed record MenuImportSummary(
    int TotalRows,
    int CreateCount,
    int UpdateCount,
    int SkipCount,
    int ErrorCount);

public sealed record MenuImportPreview(
    string FilePath,
    string WorksheetName,
    IReadOnlyList<MenuImportRowPreview> Rows,
    MenuImportSummary Summary)
{
    public IReadOnlyList<MenuImportCategorySnapshot> ExistingCategories { get; init; } = Array.Empty<MenuImportCategorySnapshot>();

    public IReadOnlyList<MenuImportDishSnapshot> ExistingDishes { get; init; } = Array.Empty<MenuImportDishSnapshot>();

    public IReadOnlyList<MenuImportRowPreview> Errors => Rows
        .Where(x => x.Action == MenuImportAction.Error)
        .ToArray();

    public bool CanImport => Summary.ErrorCount == 0 && Summary.CreateCount + Summary.UpdateCount > 0;
}

public sealed record MenuImportApplyResult(
    bool Succeeded,
    int CreatedCount,
    int UpdatedCount,
    int SkippedCount,
    IReadOnlyList<string> Messages,
    IReadOnlyList<string> Errors)
{
    public bool HasChanges => CreatedCount > 0 || UpdatedCount > 0;
}
