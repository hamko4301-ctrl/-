using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;

namespace FeniksBagan.Data;

public static class MenuImportService
{
    private static readonly IReadOnlyDictionary<string, string> HeaderAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["категория"] = "Category",
            ["category"] = "Category",
            ["блюдо"] = "Dish",
            ["dish"] = "Dish",
            ["название"] = "Dish",
            ["название блюда"] = "Dish",
            ["наименование"] = "Dish",
            ["наименование блюда"] = "Dish",
            ["цена"] = "Price",
            ["цена ₽"] = "Price",
            ["цена руб"] = "Price",
            ["price"] = "Price",
            ["вес"] = "Weight",
            ["вес объем"] = "Weight",
            ["вес объём"] = "Weight",
            ["объем"] = "Weight",
            ["объём"] = "Weight",
            ["weight"] = "Weight"
        };

    public static MenuImportPreview Analyze(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var categories = MenuRepository.Categories();
        var dishes = categories.SelectMany(x => MenuRepository.Dishes(x.Id)).ToArray();
        return Analyze(filePath, categories, dishes);
    }

    public static MenuImportPreview Analyze(
        string filePath,
        IReadOnlyCollection<MenuCategory> existingCategories,
        IReadOnlyCollection<MenuDish> existingDishes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(existingCategories);
        ArgumentNullException.ThrowIfNull(existingDishes);

        if (!File.Exists(filePath))
            throw new FileNotFoundException("Excel-файл не найден.", filePath);
        if (!string.Equals(Path.GetExtension(filePath), ".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Поддерживаются только файлы XLSX.");

        using var workbookStream = CreateReadOnlyWorkbookStream(filePath);
        using var workbook = new XLWorkbook(workbookStream);
        var worksheet = workbook.Worksheets.FirstOrDefault()
            ?? throw new InvalidDataException("В Excel-файле отсутствует первый лист.");
        var headerRow = worksheet.FirstRowUsed()
            ?? throw new InvalidDataException("Первый лист не содержит заголовков.");
        var lastRow = worksheet.LastRowUsed() ?? headerRow;
        var columns = ReadHeaders(headerRow);

        var existingByKey = BuildExistingIndex(existingCategories, existingDishes);
        var rows = new List<MenuImportRowPreview>();
        var validKeys = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var rowNumber = headerRow.RowNumber() + 1; rowNumber <= lastRow.RowNumber(); rowNumber++)
        {
            var row = worksheet.Row(rowNumber);
            var rawCategory = ReadCell(row, columns.Category);
            var rawDish = ReadCell(row, columns.Dish);
            var rawPrice = ReadCell(row, columns.Price);
            var rawWeight = ReadCell(row, columns.Weight);

            if (string.IsNullOrWhiteSpace(rawCategory) && string.IsNullOrWhiteSpace(rawDish) &&
                string.IsNullOrWhiteSpace(rawPrice) && string.IsNullOrWhiteSpace(rawWeight))
            {
                rows.Add(new MenuImportRowPreview(rowNumber, MenuImportAction.Skip, null, null, null,
                    "Пустая строка пропущена."));
                continue;
            }

            var category = NormalizeValue(rawCategory);
            var dish = NormalizeValue(rawDish);
            var weight = rawWeight.Trim();
            var sourcePrice = ParsePrice(rawPrice);
            var sourceValues = sourcePrice.HasValue
                ? new MenuImportValues(category, dish, sourcePrice.Value, weight)
                : null;

            var error = ValidateRow(category, dish, rawPrice, sourcePrice);
            if (error is not null)
            {
                rows.Add(new MenuImportRowPreview(rowNumber, MenuImportAction.Error, sourceValues, null, null, error));
                continue;
            }

            var key = BuildKey(category, dish);
            if (validKeys.TryGetValue(key, out var duplicateRow))
            {
                rows.Add(new MenuImportRowPreview(rowNumber, MenuImportAction.Error, sourceValues, null, null,
                    $"Дубликат блюда в файле: совпадает со строкой {duplicateRow} без учёта регистра и лишних пробелов."));
                continue;
            }
            validKeys[key] = rowNumber;

            if (!existingByKey.TryGetValue(key, out var existing))
            {
                rows.Add(new MenuImportRowPreview(rowNumber, MenuImportAction.Create, sourceValues, sourceValues, null, null));
                continue;
            }

            var newValues = sourceValues!;
            var existingValues = new MenuImportExistingValues(existing.Category, existing.Dish.Name, existing.Dish.Price, existing.Dish.Weight);
            var action = existing.Dish.Price == newValues.Price &&
                         string.Equals(existing.Dish.Weight.Trim(), newValues.Weight, StringComparison.Ordinal)
                ? MenuImportAction.Skip
                : MenuImportAction.Update;
            var message = action == MenuImportAction.Skip ? "Значения не изменились." : null;
            rows.Add(new MenuImportRowPreview(rowNumber, action, sourceValues, newValues, existingValues, message));
        }

        var summary = new MenuImportSummary(
            rows.Count,
            rows.Count(x => x.Action == MenuImportAction.Create),
            rows.Count(x => x.Action == MenuImportAction.Update),
            rows.Count(x => x.Action == MenuImportAction.Skip),
            rows.Count(x => x.Action == MenuImportAction.Error));
        var categorySnapshots = existingCategories
            .Select(x => new MenuImportCategorySnapshot(x.Id, x.Name, true))
            .ToArray();
        var categoryNames = existingCategories.ToDictionary(x => x.Id, x => x.Name);
        var dishSnapshots = existingDishes
            .Where(x => categoryNames.ContainsKey(x.CategoryId))
            .Select(x => new MenuImportDishSnapshot(
                x.Id, x.CategoryId, categoryNames[x.CategoryId], x.Name, x.Price, x.Weight, true))
            .ToArray();
        return new MenuImportPreview(filePath, worksheet.Name, rows, summary)
        {
            ExistingCategories = categorySnapshots,
            ExistingDishes = dishSnapshots
        };
    }

    public static MenuImportApplyResult Apply(MenuImportPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);

        var previewErrors = ValidatePreview(preview);
        if (previewErrors.Count > 0)
            return Failure(previewErrors);

        if (preview.Summary.CreateCount == 0 && preview.Summary.UpdateCount == 0)
        {
            return new MenuImportApplyResult(
                true,
                0,
                0,
                preview.Summary.SkipCount,
                new[] { "Предварительный просмотр не содержит изменений." },
                Array.Empty<string>());
        }

        using var connection = new SqliteConnection(Database.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        try
        {
            var state = ReadCurrentState(connection, transaction);
            ValidateSnapshots(preview, state);
            var plan = BuildPlan(preview, state);
            var createdCount = ExecutePlan(connection, transaction, plan, state);

            transaction.Commit();
            return new MenuImportApplyResult(
                true,
                createdCount,
                plan.Count(x => x.Action == MenuImportAction.Update),
                plan.Count(x => x.Action == MenuImportAction.Skip),
                new[] { "Импорт меню применён." },
                Array.Empty<string>());
        }
        catch (Exception exception)
        {
            var errors = new List<string> { $"Импорт меню отменён: {exception.Message}" };
            try
            {
                transaction.Rollback();
            }
            catch (Exception rollbackException)
            {
                errors.Add($"Не удалось подтвердить откат транзакции: {rollbackException.Message}");
            }
            return Failure(errors);
        }
    }

    private static IReadOnlyList<string> ValidatePreview(MenuImportPreview preview)
    {
        var errors = new List<string>();
        if (preview.Rows is null)
        {
            errors.Add("Предварительный просмотр не содержит строк.");
            return errors;
        }

        var actualSummary = new MenuImportSummary(
            preview.Rows.Count,
            preview.Rows.Count(x => x.Action == MenuImportAction.Create),
            preview.Rows.Count(x => x.Action == MenuImportAction.Update),
            preview.Rows.Count(x => x.Action == MenuImportAction.Skip),
            preview.Rows.Count(x => x.Action == MenuImportAction.Error));
        if (actualSummary != preview.Summary)
            errors.Add("Предварительный просмотр имеет несоответствующую итоговую статистику.");

        foreach (var row in preview.Rows)
        {
            if (row.Action == MenuImportAction.Error)
            {
                errors.Add($"Строка {row.RowNumber}: {row.Error ?? "содержит ошибку"}.");
                continue;
            }

            if (row.Action is MenuImportAction.Create or MenuImportAction.Update)
            {
                if (row.SourceValues is null || row.NewValues is null)
                    errors.Add($"Строка {row.RowNumber}: отсутствуют значения для применения.");
if (row.Action == MenuImportAction.Update && row.ExistingValues is null)
                    errors.Add($"Строка {row.RowNumber}: отсутствуют исходные значения для проверки конфликта.");
            }
        }

        var duplicateKeys = preview.Rows
            .Where(x => x.Action is MenuImportAction.Create or MenuImportAction.Update)
            .Where(x => x.NewValues is not null)
            .GroupBy(x => BuildKey(x.NewValues!.Category, x.NewValues.Dish), StringComparer.Ordinal)
            .Where(x => x.Count() > 1)
            .Select(x => x.Key)
            .ToArray();
        foreach (var key in duplicateKeys)
            errors.Add($"Предварительный просмотр содержит неоднозначный ключ блюда «{key.Replace('\u001F', '/') }».");

        return errors;
    }

    private static void ValidateSnapshots(MenuImportPreview preview, CurrentMenuState state)
    {
        var relevantKeys = preview.Rows
            .Where(x => x.Action is MenuImportAction.Create or MenuImportAction.Update or MenuImportAction.Skip)
            .Where(x => x.SourceValues is not null)
            .Select(x => BuildKey(x.SourceValues!.Category, x.SourceValues.Dish))
            .ToHashSet(StringComparer.Ordinal);
        var relevantCategories = preview.Rows
            .Where(x => x.Action is MenuImportAction.Create or MenuImportAction.Update or MenuImportAction.Skip)
            .Where(x => x.SourceValues is not null)
            .Select(x => NormalizeValue(x.SourceValues!.Category))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var snapshot in preview.ExistingCategories)
        {
            if (!relevantCategories.Contains(NormalizeValue(snapshot.Name)))
                continue;
            var current = state.CategoriesById.FirstOrDefault(x => x.Id == snapshot.Id);
            if (current is null || !string.Equals(NormalizeValue(current.Name), NormalizeValue(snapshot.Name), StringComparison.Ordinal) || !current.IsActive)
                throw new InvalidOperationException($"Категория «{snapshot.Name}» изменилась после формирования предварительного просмотра.");
        }

        foreach (var snapshot in preview.ExistingDishes)
        {
            var key = BuildKey(snapshot.Category, snapshot.Name);
            if (!relevantKeys.Contains(key))
                continue;
            var current = state.DishesById.FirstOrDefault(x => x.Id == snapshot.Id);
            if (current is null || current.CategoryId != snapshot.CategoryId ||
                !string.Equals(NormalizeValue(current.Name), NormalizeValue(snapshot.Name), StringComparison.Ordinal) ||
                current.Price != snapshot.Price || !string.Equals(current.Weight.Trim(), snapshot.Weight.Trim(), StringComparison.Ordinal) ||
                !current.IsActive)
                throw new InvalidOperationException($"Блюдо «{snapshot.Name}» изменилось после формирования предварительного просмотра.");
        }
    }

    private static List<ImportPlanItem> BuildPlan(MenuImportPreview preview, CurrentMenuState state)
    {
        var plan = new List<ImportPlanItem>();
        foreach (var row in preview.Rows)
        {
            if (row.Action == MenuImportAction.Skip && row.SourceValues is null)
            {
                plan.Add(new ImportPlanItem(row, null, null));
                continue;
            }
            if (row.Action == MenuImportAction.Skip)
            {
                var existing = FindUniqueDish(state, row.SourceValues!, row.RowNumber);
                EnsureMatchesPreview(existing, row, row.RowNumber);
                plan.Add(new ImportPlanItem(row, existing, FindCategory(state, row.SourceValues!.Category, row.RowNumber)));
                continue;
            }

            var values = row.NewValues!;
            var category = FindCategory(state, values.Category, row.RowNumber);
            if (row.Action == MenuImportAction.Create)
            {
                if (state.DishesByKey.TryGetValue(BuildKey(values.Category, values.Dish), out var existingMatches))
                {
                    if (existingMatches.Count != 1)
                        throw new InvalidOperationException($"Строка {row.RowNumber}: блюдо уже существует в неоднозначном виде после формирования предварительного просмотра.");
                    var existing = existingMatches[0];
                    if (!existing.IsActive || existing.Price != values.Price ||
                        !string.Equals(existing.Weight.Trim(), values.Weight.Trim(), StringComparison.Ordinal))
                        throw new InvalidOperationException($"Строка {row.RowNumber}: блюдо уже существует после формирования предварительного просмотра, но его значения отличаются.");
                    plan.Add(new ImportPlanItem(row, existing, category, MenuImportAction.Skip));
                    continue;
                }
                if (category is not null && !category.IsActive)
                    throw new InvalidOperationException($"Строка {row.RowNumber}: категория «{values.Category}» стала неактивной.");
            }
            else
            {
                var source = row.SourceValues
                    ?? throw new InvalidOperationException($"Строка {row.RowNumber}: отсутствуют исходные значения для поиска существующего блюда.");
                var existing = FindUniqueDish(state, source, row.RowNumber);
                EnsureMatchesPreview(existing, row, row.RowNumber);
                if (category is not null && !category.IsActive)
                    throw new InvalidOperationException($"Строка {row.RowNumber}: целевая категория «{values.Category}» неактивна.");
                if (state.DishesByKey.TryGetValue(BuildKey(values.Category, values.Dish), out var targetMatches) &&
                    targetMatches.Any(x => x.Id != existing.Id))
                    throw new InvalidOperationException($"Строка {row.RowNumber}: в целевой категории уже есть другое блюдо с таким названием.");
                plan.Add(new ImportPlanItem(row, existing, category));
                continue;
            }
            plan.Add(new ImportPlanItem(row, null, category));
        }
        return plan;
    }

    private static int ExecutePlan(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<ImportPlanItem> plan, CurrentMenuState state)
    {
        var created = 0;
        var categories = state.CategoriesByKey.ToDictionary(
            x => x.Key,
            x => x.Value.Count == 1
                ? x.Value[0]
                : throw new InvalidOperationException($"Категория «{x.Key}» неоднозначна."),
            StringComparer.Ordinal);
        foreach (var item in plan.Where(x => (x.Action is MenuImportAction.Create or MenuImportAction.Update) && x.Category is null))
        {
            var values = item.Row.NewValues!;
            if (categories.ContainsKey(NormalizeValue(values.Category)))
                continue;
            using var categoryInsert = connection.CreateCommand();
            categoryInsert.Transaction = transaction;
            categoryInsert.CommandText = "INSERT INTO MenuCategories(Name,IsActive) VALUES($name,1); SELECT last_insert_rowid();";
            categoryInsert.Parameters.AddWithValue("$name", values.Category.Trim());
            var categoryId = Convert.ToInt64(categoryInsert.ExecuteScalar());
            categories[NormalizeValue(values.Category)] = new CurrentCategory(categoryId, values.Category.Trim(), true);
        }

        foreach (var item in plan)
        {
            if (item.Action == MenuImportAction.Skip)
                continue;
            var values = item.Row.NewValues!;
            var category = item.Category ?? categories[NormalizeValue(values.Category)];
            if (item.Action == MenuImportAction.Create)
            {
                using var dishInsert = connection.CreateCommand();
                dishInsert.Transaction = transaction;
                dishInsert.CommandText = "INSERT INTO MenuDishes(CategoryId,Name,Price,Weight,IsActive) VALUES($category,$name,$price,$weight,1);";
                dishInsert.Parameters.AddWithValue("$category", category.Id);
                dishInsert.Parameters.AddWithValue("$name", values.Dish.Trim());
                dishInsert.Parameters.AddWithValue("$price", values.Price.ToString(CultureInfo.InvariantCulture));
                dishInsert.Parameters.AddWithValue("$weight", values.Weight.Trim());
                dishInsert.ExecuteNonQuery();
                created++;
            }
            else
            {
                using var dishUpdate = connection.CreateCommand();
                dishUpdate.Transaction = transaction;
                dishUpdate.CommandText = "UPDATE MenuDishes SET CategoryId=$category,Name=$name,Price=$price,Weight=$weight WHERE Id=$id";
                dishUpdate.Parameters.AddWithValue("$category", category.Id);
                dishUpdate.Parameters.AddWithValue("$name", values.Dish.Trim());
                dishUpdate.Parameters.AddWithValue("$price", values.Price.ToString(CultureInfo.InvariantCulture));
                dishUpdate.Parameters.AddWithValue("$weight", values.Weight.Trim());
                dishUpdate.Parameters.AddWithValue("$id", item.Dish!.Id);
                if (dishUpdate.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException($"Строка {item.Row.RowNumber}: блюдо не найдено при обновлении.");
            }
        }
        return created;
    }

    private static CurrentDish FindUniqueDish(CurrentMenuState state, MenuImportValues values, int rowNumber)
    {
        if (!state.DishesByKey.TryGetValue(BuildKey(values.Category, values.Dish), out var matches) || matches.Count != 1)
            throw new InvalidOperationException($"Строка {rowNumber}: блюдо «{values.Category} / {values.Dish}» отсутствует или неоднозначно.");
        return matches[0];
    }

    private static CurrentCategory? FindCategory(CurrentMenuState state, string name, int rowNumber)
    {
        if (!state.CategoriesByKey.TryGetValue(NormalizeValue(name), out var matches))
            return null;
        if (matches.Count != 1)
            throw new InvalidOperationException($"Строка {rowNumber}: категория «{name}» неоднозначна.");
        return matches[0];
    }

    private static void EnsureMatchesPreview(CurrentDish current, MenuImportRowPreview row, int rowNumber)
    {
        var existing = row.ExistingValues
            ?? throw new InvalidOperationException($"Строка {rowNumber}: отсутствуют исходные значения для проверки.");
        if (!string.Equals(NormalizeValue(existing.Category), NormalizeValue(current.Category), StringComparison.Ordinal) ||
            !string.Equals(NormalizeValue(existing.Dish), NormalizeValue(current.Name), StringComparison.Ordinal) ||
            existing.Price != current.Price || !string.Equals(existing.Weight.Trim(), current.Weight.Trim(), StringComparison.Ordinal) ||
            !current.IsActive)
            throw new InvalidOperationException($"Строка {rowNumber}: блюдо изменилось после формирования предварительного просмотра.");
    }

    private static CurrentMenuState ReadCurrentState(SqliteConnection connection, SqliteTransaction transaction)
    {
        var categories = new List<CurrentCategory>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT Id,Name,IsActive FROM MenuCategories";
            using var reader = command.ExecuteReader();
            while (reader.Read()) categories.Add(new CurrentCategory(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2) != 0));
        }

        var categoryNames = categories.ToDictionary(x => x.Id, x => x.Name);
        var dishes = new List<CurrentDish>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT Id,CategoryId,Name,Price,Weight,IsActive FROM MenuDishes";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!categoryNames.TryGetValue(reader.GetInt64(1), out var category))
                    throw new InvalidOperationException("В меню найдено блюдо без существующей категории.");
                dishes.Add(new CurrentDish(
                    reader.GetInt64(0), reader.GetInt64(1), category, reader.GetString(2),
                    decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture), reader.GetString(4), reader.GetInt64(5) != 0));
            }
        }
        return new CurrentMenuState(categories, dishes);
    }

    private static MenuImportApplyResult Failure(IEnumerable<string> errors) =>
        new(false, 0, 0, 0, Array.Empty<string>(), errors.ToArray());

    private sealed record CurrentCategory(long Id, string Name, bool IsActive);

    private sealed record CurrentDish(long Id, long CategoryId, string Category, string Name,
        decimal Price, string Weight, bool IsActive);

    private sealed class CurrentMenuState
    {
        public CurrentMenuState(IReadOnlyList<CurrentCategory> categories, IReadOnlyList<CurrentDish> dishes)
        {
            CategoriesById = categories;
            DishesById = dishes;
            CategoriesByKey = categories.GroupBy(x => NormalizeValue(x.Name), StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);
            DishesByKey = dishes.GroupBy(x => BuildKey(x.Category, x.Name), StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);
        }

        public IReadOnlyList<CurrentCategory> CategoriesById { get; }
        public IReadOnlyList<CurrentDish> DishesById { get; }
        public Dictionary<string, List<CurrentCategory>> CategoriesByKey { get; }
        public Dictionary<string, List<CurrentDish>> DishesByKey { get; }
    }

    private sealed record ImportPlanItem(
        MenuImportRowPreview Row,
        CurrentDish? Dish,
        CurrentCategory? Category,
        MenuImportAction? PlannedAction = null)
    {
        public MenuImportAction Action => PlannedAction ?? Row.Action;
    }

    private static (int Category, int Dish, int Price, int Weight) ReadHeaders(IXLRow headerRow)
    {
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var cell in headerRow.CellsUsed())
        {
            var header = NormalizeHeader(cell.GetString());
            if (header.Length == 0) continue;
            if (!HeaderAliases.TryGetValue(header, out var canonical)) continue;
            if (!found.TryAdd(canonical, cell.Address.ColumnNumber))
                throw new InvalidDataException($"Заголовок «{cell.GetString().Trim()}» указан более одного раза.");
        }

        var missing = new[] { "Category", "Dish", "Price", "Weight" }
            .Where(x => !found.ContainsKey(x))
            .Select(DisplayHeader)
            .ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException("Отсутствуют обязательные столбцы: " + string.Join(", ", missing) + ".");

        return (found["Category"], found["Dish"], found["Price"], found["Weight"]);
    }

    private static Dictionary<string, (string Category, MenuDish Dish)> BuildExistingIndex(
        IReadOnlyCollection<MenuCategory> categories,
        IReadOnlyCollection<MenuDish> dishes)
    {
        var categoryNames = categories.ToDictionary(x => x.Id, x => NormalizeValue(x.Name));
        var result = new Dictionary<string, (string Category, MenuDish Dish)>(StringComparer.Ordinal);
        foreach (var dish in dishes)
        {
            if (!categoryNames.TryGetValue(dish.CategoryId, out var category)) continue;
            var key = BuildKey(category, NormalizeValue(dish.Name));
            if (!result.TryAdd(key, (category, dish)))
                throw new InvalidDataException($"В текущем активном меню найден неоднозначный ключ «{category} / {dish.Name}».");
        }
        return result;
    }

    private static string? ValidateRow(string category, string dish, string rawPrice, decimal? price)
    {
        if (category.Length == 0) return "Категория не заполнена.";
        if (dish.Length == 0) return "Блюдо не заполнено.";
        if (string.IsNullOrWhiteSpace(rawPrice)) return "Цена не заполнена.";
        if (!price.HasValue) return "Цена должна быть неотрицательным числом с максимум двумя знаками после запятой.";
        return null;
    }

    private static decimal? ParsePrice(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim()
            .Replace('\u00A0', ' ').Replace(" ", "")
            .Replace("₽", "").Replace("руб.", "", StringComparison.OrdinalIgnoreCase)
            .Replace("руб", "", StringComparison.OrdinalIgnoreCase).Trim();

        var commaCount = normalized.Count(x => x == ',');
        var dotCount = normalized.Count(x => x == '.');
        if (commaCount == 1 && dotCount == 0)
            normalized = normalized.Replace(',', '.');
        else if (commaCount > 0 && dotCount > 0)
        {
            if (normalized.LastIndexOf(',') > normalized.LastIndexOf('.'))
                normalized = normalized.Replace(".", "").Replace(',', '.');
            else
                normalized = normalized.Replace(",", "");
        }
        else if (commaCount > 1)
            normalized = normalized.Replace(",", "");
        else if (dotCount > 1)
            normalized = normalized.Replace(".", "");

        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price))
            return null;
        if (price < 0m || decimal.Round(price, 2, MidpointRounding.AwayFromZero) != price)
            return null;
        return price;
    }

    private static string ReadCell(IXLRow row, int column) => row.Cell(column).GetFormattedString().Trim();

    private static MemoryStream CreateReadOnlyWorkbookStream(string filePath)
    {
        using var source = File.OpenRead(filePath);
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: false);
        var sanitized = new MemoryStream();
        using (var output = new ZipArchive(sanitized, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in archive.Entries)
            {
                var target = output.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using var input = entry.Open();
                using var targetStream = target.Open();
                if (!IsWorksheetEntry(entry.FullName))
                {
                    input.CopyTo(targetStream);
                    continue;
                }

                var document = XDocument.Load(input, System.Xml.Linq.LoadOptions.PreserveWhitespace);
                document.Descendants()
                    .Where(x => string.Equals(x.Name.LocalName, "autoFilter", StringComparison.Ordinal))
                    .Remove();
                document.Save(targetStream, System.Xml.Linq.SaveOptions.DisableFormatting);
            }
        }

        sanitized.Position = 0;
        return sanitized;
    }

    private static bool IsWorksheetEntry(string entryName) =>
        entryName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) &&
        entryName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeHeader(string? value)
    {
        var normalized = NormalizeValue(value)
            .Replace(".", "")
            .Replace(",", "")
            .Replace("/", " ")
            .Replace("_", " ");
        return Regex.Replace(normalized, @"\s+", " ").Trim();
    }

    private static string NormalizeValue(string? value) =>
        Regex.Replace((value ?? string.Empty).Trim(), @"\s+", " ").ToUpperInvariant();

    private static string BuildKey(string category, string dish) =>
        NormalizeValue(category) + "\u001F" + NormalizeValue(dish);

    private static string DisplayHeader(string canonical) => canonical switch
    {
        "Category" => "Категория",
        "Dish" => "Блюдо",
        "Price" => "Цена",
        "Weight" => "Вес",
        _ => canonical
    };
}
