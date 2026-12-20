using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using FeniksBagan.Data;

namespace FeniksBagan.Views.Settings;

public sealed class MenuImportStatusEventArgs : EventArgs
{
    public MenuImportStatusEventArgs(string message, bool isSuccess) { Message = message; IsSuccess = isSuccess; }
    public string Message { get; }
    public bool IsSuccess { get; }
}

public partial class MenuImportControl : UserControl
{
    private AppUser? _user;
    private string? _selectedFilePath;
    private MenuImportPreview? _preview;
    private bool _operationInProgress;

    public MenuImportControl() { InitializeComponent(); ResetPreview(); }
    public event EventHandler<MenuImportStatusEventArgs>? StatusChanged;

    public void Initialize(AppUser user)
    {
        RoleAccess.Require(user, "Administrator");
        _user = user;
    }

    private void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        if (_operationInProgress) return;
        var picker = new OpenFileDialog { Title = "Выберите файл меню Excel", Filter = "Файлы Excel (*.xlsx)|*.xlsx", CheckFileExists = true, Multiselect = false };
        if (picker.ShowDialog() != true) return;
        _selectedFilePath = picker.FileName; ResetPreview();
        SelectedFileNameText.Text = Path.GetFileName(_selectedFilePath); SelectedFilePathText.Text = _selectedFilePath;
        CheckButton.IsEnabled = true; StatusText.Text = "Файл выбран. Нажмите «ПРОВЕРИТЬ» для формирования предварительного просмотра.";
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (_operationInProgress) return; if (string.IsNullOrWhiteSpace(_selectedFilePath)) { ShowInfo("Сначала выберите XLSX-файл."); return; }
        if (!string.Equals(Path.GetExtension(_selectedFilePath), ".xlsx", StringComparison.OrdinalIgnoreCase)) { ShowInfo("Поддерживаются только файлы XLSX."); return; }
        var filePath = _selectedFilePath; SetOperationState(true, "Проверка файла выполняется…");
        try
        {
            var preview = await Task.Run(() => MenuImportService.Analyze(filePath));
            if (!string.Equals(_selectedFilePath, filePath, StringComparison.Ordinal)) return;
            _preview = preview; RenderPreview(preview);
            var status = preview.Summary.ErrorCount == 0
                ? "Проверка завершена. Корректные строки готовы к импорту."
                : $"Проверка завершена: корректные строки готовы к импорту, ошибочные будут пропущены ({preview.Summary.ErrorCount}).";
            StatusText.Text = status; StatusChanged?.Invoke(this, new MenuImportStatusEventArgs(status, preview.CanImport));
        }
        catch (Exception exception) { ResetPreview(); ShowError("Не удалось проверить Excel-файл", exception); StatusChanged?.Invoke(this, new MenuImportStatusEventArgs(exception.Message, false)); }
        finally { SetOperationState(false, StatusText.Text); }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_operationInProgress) return; PreviewGrid.CommitEdit(DataGridEditingUnit.Cell, true); PreviewGrid.CommitEdit(DataGridEditingUnit.Row, true); RebuildEditedPreview(); if (_preview is not { CanImport: true } preview) { ShowInfo("Сначала выберите файл и выполните проверку. Для импорта должна быть хотя бы одна корректная новая или изменённая позиция."); return; }
        var confirmation = MessageBox.Show($"Изменения будут записаны в меню.\n\nНовых категорий: {CountNewCategories(preview)}\nНовых блюд: {preview.Summary.CreateCount}\nОбновляемых блюд: {preview.Summary.UpdateCount}\nПропускаемых строк без изменений: {preview.Summary.SkipCount}\nОшибочных строк (будут пропущены): {preview.Summary.ErrorCount}\n\nПродолжить импорт корректных строк?", "Подтверждение импорта", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirmation != MessageBoxResult.Yes) return;
        SetOperationState(true, "Импорт выполняется в транзакции…");
        try
        {
            var result = await Task.Run(() => MenuImportService.Apply(preview));
            if (!result.Succeeded)
            {
                ErrorsBox.Text = string.Join(Environment.NewLine, result.Errors); ErrorsBox.Visibility = Visibility.Visible;
                StatusText.Text = "Импорт не выполнен. Исправьте причину и повторите проверку файла.";
                ShowError("Импорт отменён", result.Errors.Count == 0 ? new InvalidOperationException("Операция завершилась без сообщения об ошибке.") : new InvalidOperationException(string.Join(Environment.NewLine, result.Errors)));
                StatusChanged?.Invoke(this, new MenuImportStatusEventArgs(StatusText.Text, false)); return;
            }
            StatusText.Text = $"Импорт завершён. Создано блюд: {result.CreatedCount}; обновлено блюд: {result.UpdatedCount}; пропущено строк (включая ошибки): {result.SkippedCount}.";
            StatusChanged?.Invoke(this, new MenuImportStatusEventArgs(StatusText.Text, true));
        }
        catch (Exception exception) { StatusText.Text = "Импорт не выполнен. Проверьте сообщение об ошибке и повторите проверку."; ShowError("Ошибка импорта", exception); StatusChanged?.Invoke(this, new MenuImportStatusEventArgs(exception.Message, false)); }
        finally { SetOperationState(false, StatusText.Text); }
    }

    private void RenderPreview(MenuImportPreview preview)
    {
        PreviewGrid.ItemsSource = preview.Rows.Select(x => new MenuImportPreviewRow(x)).ToArray();
        TotalText.Text = preview.Summary.TotalRows.ToString(); NewCategoriesText.Text = CountNewCategories(preview).ToString(); CreateText.Text = preview.Summary.CreateCount.ToString(); UpdateText.Text = preview.Summary.UpdateCount.ToString(); SkipText.Text = preview.Summary.SkipCount.ToString(); ErrorText.Text = preview.Summary.ErrorCount.ToString();
        var errors = preview.Errors.Where(x => !string.IsNullOrWhiteSpace(x.Error)).Select(x => $"Строка {x.RowNumber}: {x.Error}").ToArray(); ErrorsBox.Text = string.Join(Environment.NewLine, errors); ErrorsBox.Visibility = errors.Length == 0 ? Visibility.Collapsed : Visibility.Visible; ImportButton.IsEnabled = preview.CanImport;
    }

    private void ResetPreview()
    {
        _preview = null; PreviewGrid.ItemsSource = null; TotalText.Text = "—"; NewCategoriesText.Text = "—"; CreateText.Text = "—"; UpdateText.Text = "—"; SkipText.Text = "—"; ErrorText.Text = "—"; ErrorsBox.Clear(); ErrorsBox.Visibility = Visibility.Collapsed; ImportButton.IsEnabled = false;
    }

    private void SetOperationState(bool busy, string status)
    {
        _operationInProgress = busy; ChooseFileButton.IsEnabled = !busy; CheckButton.IsEnabled = !busy && !string.IsNullOrWhiteSpace(_selectedFilePath); ImportButton.IsEnabled = !busy && _preview?.CanImport == true; Cursor = busy ? System.Windows.Input.Cursors.Wait : null; StatusText.Text = status;
    }

    private static int CountNewCategories(MenuImportPreview preview)
    {
        var existing = preview.ExistingCategories.Select(x => Normalize(x.Name)).ToHashSet(StringComparer.Ordinal);
        return preview.Rows.Where(x => (x.Action is MenuImportAction.Create or MenuImportAction.Update) && x.NewValues is not null).Select(x => Normalize(x.NewValues!.Category)).Where(x => !existing.Contains(x)).Distinct(StringComparer.Ordinal).Count();
    }

    private static string Normalize(string value) => Regex.Replace(value.Trim(), @"\s+", " ").ToUpperInvariant();
    private static void ShowInfo(string message) => MessageBox.Show(message, "Импорт меню", MessageBoxButton.OK, MessageBoxImage.Information);
    private static void ShowError(string title, Exception exception) => MessageBox.Show(exception.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    private void PreviewGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(RebuildEditedPreview), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void RebuildEditedPreview()
    {
        if (_preview is null || PreviewGrid.ItemsSource is not IEnumerable<MenuImportPreviewRow> editedRows) return;
        var rows = new List<MenuImportRowPreview>();
        foreach (var item in editedRows)
        {
            var original = item.Original;
            if (original.SourceValues is null)
            {
                rows.Add(original);
                continue;
            }

            var category = item.EditableCategory.Trim();
            var dish = item.EditableDish.Trim();
            var weight = item.EditableWeight.Trim();
            if (original.Action == MenuImportAction.Error && original.SourceValues is not null &&
                Normalize(category) == Normalize(original.SourceValues.Category) &&
                Normalize(dish) == Normalize(original.SourceValues.Dish) &&
                decimal.TryParse(item.EditablePrice, NumberStyles.Number, CultureInfo.CurrentCulture, out var unchangedPrice) &&
                unchangedPrice == original.SourceValues.Price &&
                string.Equals(weight, original.SourceValues.Weight, StringComparison.Ordinal))
            {
                item.Action = "ERROR";
                item.Error = original.Error ?? "Строка содержит ошибку и будет пропущена.";
                rows.Add(original);
                continue;
            }
            if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(dish))
            {
                item.Action = "ERROR";
                item.Error = "Категория и название блюда обязательны.";
                rows.Add(original with { Action = MenuImportAction.Error, NewValues = null, Error = item.Error });
                continue;
            }
            if (!decimal.TryParse(item.EditablePrice, NumberStyles.Number, CultureInfo.CurrentCulture, out var price) &&
                !decimal.TryParse(item.EditablePrice, NumberStyles.Number, CultureInfo.InvariantCulture, out price))
            {
                item.Action = "ERROR";
                item.Error = "Укажите корректную цену.";
                rows.Add(original with { Action = MenuImportAction.Error, NewValues = null, Error = item.Error });
                continue;
            }
            if (price < 0)
            {
                item.Action = "ERROR";
                item.Error = "Цена не может быть отрицательной.";
                rows.Add(original with { Action = MenuImportAction.Error, NewValues = null, Error = item.Error });
                continue;
            }

            var values = new MenuImportValues(category, dish, price, weight);
            var action = original.ExistingValues is null
                ? MenuImportAction.Create
                : Normalize(category) == Normalize(original.ExistingValues.Category) &&
                  Normalize(dish) == Normalize(original.ExistingValues.Dish) &&
                  price == original.ExistingValues.Price &&
                  string.Equals(weight, original.ExistingValues.Weight.Trim(), StringComparison.Ordinal)
                    ? MenuImportAction.Skip : MenuImportAction.Update;
            item.Action = action.ToString().ToUpperInvariant();
            item.Error = action == MenuImportAction.Skip ? "Значения не изменились." : "";
            rows.Add(original with { Action = action, NewValues = values, Error = action == MenuImportAction.Skip ? item.Error : null });
        }

        var summary = new MenuImportSummary(rows.Count,
            rows.Count(x => x.Action == MenuImportAction.Create),
            rows.Count(x => x.Action == MenuImportAction.Update),
            rows.Count(x => x.Action == MenuImportAction.Skip),
            rows.Count(x => x.Action == MenuImportAction.Error));
        _preview = _preview with { Rows = rows, Summary = summary };
        TotalText.Text = summary.TotalRows.ToString();
        NewCategoriesText.Text = CountNewCategories(_preview).ToString();
        CreateText.Text = summary.CreateCount.ToString();
        UpdateText.Text = summary.UpdateCount.ToString();
        SkipText.Text = summary.SkipCount.ToString();
        ErrorText.Text = summary.ErrorCount.ToString();
        var errors = rows.Where(x => x.Action == MenuImportAction.Error && !string.IsNullOrWhiteSpace(x.Error))
            .Select(x => $"Строка {x.RowNumber}: {x.Error}").ToArray();
        ErrorsBox.Text = string.Join(Environment.NewLine, errors);
        ErrorsBox.Visibility = errors.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        PreviewGrid.Items.Refresh();
        ImportButton.IsEnabled = !_operationInProgress && _preview.CanImport;
    }

    private sealed class MenuImportPreviewRow
    {
        public MenuImportPreviewRow(MenuImportRowPreview row)
        {
            Original = row;
            RowNumber = row.RowNumber;
            Action = row.Action.ToString().ToUpperInvariant();
            Category = row.SourceValues?.Category ?? row.NewValues?.Category ?? "—";
            Dish = row.SourceValues?.Dish ?? row.NewValues?.Dish ?? "—";
            OldPrice = row.ExistingValues is null ? "—" : row.ExistingValues.Price.ToString("0.##");
            NewPrice = row.NewValues is null ? "—" : row.NewValues.Price.ToString("0.##");
            OldWeight = row.ExistingValues?.Weight ?? "—";
            NewWeight = row.NewValues?.Weight ?? "—";
            Error = row.Error ?? string.Empty;
            EditableCategory = row.NewValues?.Category ?? row.SourceValues?.Category ?? "";
            EditableDish = row.NewValues?.Dish ?? row.SourceValues?.Dish ?? "";
            EditablePrice = row.NewValues?.Price.ToString("0.##", CultureInfo.CurrentCulture) ?? "";
            EditableWeight = row.NewValues?.Weight ?? "";
        }
        public MenuImportRowPreview Original { get; }
        public int RowNumber { get; }
        public string Action { get; set; }
        public string Category { get; }
        public string Dish { get; }
        public string OldPrice { get; }
        public string NewPrice { get; }
        public string OldWeight { get; }
        public string NewWeight { get; }
        public string Error { get; set; }
        public string EditableCategory { get; set; }
        public string EditableDish { get; set; }
        public string EditablePrice { get; set; }
        public string EditableWeight { get; set; }
    }
}
