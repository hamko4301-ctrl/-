using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using FeniksBagan.Data;

namespace FeniksBagan.Views.Settings;

public sealed class AdminMenuStatusEventArgs : EventArgs
{
    public AdminMenuStatusEventArgs(string message, bool isSuccess) { Message = message; IsSuccess = isSuccess; }
    public string Message { get; }
    public bool IsSuccess { get; }
}

public partial class AdminMenuControl : UserControl
{
    private AppUser? _user;
    private MenuCategory? SelectedCategory => CategoriesList.SelectedItem as MenuCategory;
    private MenuCategory? SelectedDishCategory => DishCategoriesList.SelectedItem as MenuCategory;
    private MenuDish? SelectedDish => DishesList.SelectedItem as MenuDish;
    private MenuModifier? SelectedModifier => ModifiersList.SelectedItem as MenuModifier;

    public AdminMenuControl() { InitializeComponent(); }
    public event EventHandler<AdminMenuStatusEventArgs>? StatusChanged;

    public void Initialize(AppUser user)
    {
        RoleAccess.Require(user, "Administrator");
        _user = user;
        ReloadAll();
    }

    private void EnsureInitialized() { if (_user is null) throw new InvalidOperationException("Редактор меню не инициализирован."); RoleAccess.Require(_user, "Administrator"); }

    private void ReloadAll()
    {
        var selectedCategoryId = SelectedCategory?.Id;
        var selectedDishCategoryId = SelectedDishCategory?.Id;
        CategoriesList.ItemsSource = MenuRepository.Categories();
        DishCategoriesList.ItemsSource = MenuRepository.Categories();
        ModifiersList.ItemsSource = MenuRepository.AllModifiers();
        if (selectedCategoryId.HasValue) CategoriesList.SelectedItem = MenuRepository.Categories().FirstOrDefault(x => x.Id == selectedCategoryId);
        if (CategoriesList.SelectedItem == null && CategoriesList.Items.Count > 0) CategoriesList.SelectedIndex = 0;
        if (selectedDishCategoryId.HasValue) DishCategoriesList.SelectedItem = MenuRepository.Categories().FirstOrDefault(x => x.Id == selectedDishCategoryId);
        if (DishCategoriesList.SelectedItem == null && DishCategoriesList.Items.Count > 0) DishCategoriesList.SelectedIndex = 0;
        RefreshDishes(); RefreshDetails();
    }

    private void RefreshDishes()
    {
        var id = SelectedDishCategory?.Id;
        DishesList.ItemsSource = id.HasValue ? MenuRepository.Dishes(id.Value) : null;
    }

    private void RefreshDetails()
    {
        var c = SelectedCategory;
        CategoryDetails.Text = c == null ? "Категория не выбрана." : $"Название: {c.Name}\nИконка: {c.Icon}\nФото: {c.PhotoPath ?? "не задано"}";
        var d = SelectedDish;
        DishDetails.Text = d == null ? "Блюдо не выбрано." : $"{d.Name}\nЦена: {d.Price:0.00} ₽\nВес / объём: {d.Weight}\nФото: {d.PhotoPath ?? "не задано"}";
        DishPhotoPreview.Source = null;
        DishPhotoPreview.Visibility = Visibility.Collapsed;
        if (d is not null && !string.IsNullOrWhiteSpace(d.PhotoPath) && File.Exists(d.PhotoPath))
        {
            try { var preview = new BitmapImage(); preview.BeginInit(); preview.CacheOption = BitmapCacheOption.OnLoad; preview.UriSource = new Uri(d.PhotoPath, UriKind.Absolute); preview.EndInit(); preview.Freeze(); DishPhotoPreview.Source = preview; DishPhotoPreview.Visibility = Visibility.Visible; }
            catch { /* Повреждённое изображение не должно ломать редактор меню. */ }
        }
        var m = SelectedModifier;
        ModifierDetails.Text = m == null ? "Модификатор не выбран." : $"{m.Name}\nЦена: {m.Price:0.00} ₽";
    }

    private void SetStatus(string message, bool isSuccess) => StatusChanged?.Invoke(this, new AdminMenuStatusEventArgs(message, isSuccess));
    private void Category_Changed(object sender, SelectionChangedEventArgs e) => RefreshDetails();
    private void DishCategory_Changed(object sender, SelectionChangedEventArgs e) { RefreshDishes(); RefreshDetails(); }
    private void Dish_Changed(object sender, SelectionChangedEventArgs e) => RefreshDetails();
    private void Modifier_Changed(object sender, SelectionChangedEventArgs e) => RefreshDetails();

    private void NewCategory_Click(object sender, RoutedEventArgs e)
    {
        var name = Ask("Название категории"); if (string.IsNullOrWhiteSpace(name)) return;
        var icon = Ask("Иконка или эмодзи (необязательно)") ?? "";
        var photo = ChooseAndCopyPhoto();
        try { EnsureInitialized(); MenuRepository.AddCategory(_user!, name); var created = MenuRepository.Categories().FirstOrDefault(x => x.Name == name.Trim()); if (created != null) MenuRepository.UpdateCategory(_user!, created.Id, name, icon, photo); ReloadAll(); SetStatus("Категория меню сохранена.", true); }
        catch (Exception ex) { Error(ex); SetStatus(ex.Message, false); }
    }

    private void EditCategory_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCategory is not { } c) { Info("Выберите категорию."); return; }
        var name = Ask("Название категории", c.Name); if (name == null) return;
        var icon = Ask("Иконка или эмодзи", c.Icon); if (icon == null) return;
        var photo = Ask("Путь к фотографии (пусто — без фото)", c.PhotoPath ?? ""); if (photo == null) return;
        try { EnsureInitialized(); MenuRepository.UpdateCategory(_user!, c.Id, name, icon, string.IsNullOrWhiteSpace(photo) ? null : photo); ReloadAll(); SetStatus("Категория меню изменена.", true); } catch (Exception ex) { Error(ex); SetStatus(ex.Message, false); }
    }

    private void DeleteCategory_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCategory is not { } c) { Info("Выберите категорию."); return; }
        var password = ConfirmDelete($"Удалить категорию «{c.Name}»?"); if (password == null) return;
        try { EnsureInitialized(); MenuRepository.DeactivateCategory(_user!, c.Id, password); ReloadAll(); SetStatus("Категория меню архивирована.", true); } catch (Exception ex) { Error(ex); SetStatus(ex.Message, false); }
    }

    private void NewDish_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDishCategory is not { } c) { Info("Сначала выберите категорию."); return; }
        var name = Ask("Название блюда"); if (string.IsNullOrWhiteSpace(name)) return;
        var priceText = Ask("Цена, ₽", "0"); if (!decimal.TryParse(priceText, NumberStyles.Number, CultureInfo.CurrentCulture, out var price) || price < 0) { Info("Введите корректную неотрицательную цену."); return; }
        var weight = Ask("Вес / объём", "") ?? "";
        var photo = ChooseAndCopyPhoto();
        try { EnsureInitialized(); MenuRepository.AddDish(_user!, c.Id, name, price, weight, photo); RefreshDishes(); SetStatus("Блюдо сохранено.", true); } catch (Exception ex) { Error(ex); SetStatus(ex.Message, false); }
    }

    private void EditDish_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDish is not { } d) { Info("Выберите блюдо."); return; }
        var name = Ask("Название блюда", d.Name); if (name == null) return;
        var priceText = Ask("Цена, ₽", d.Price.ToString(CultureInfo.CurrentCulture)); if (!decimal.TryParse(priceText, NumberStyles.Number, CultureInfo.CurrentCulture, out var price) || price < 0) { Info("Введите корректную неотрицательную цену."); return; }
        var weight = Ask("Вес / объём", d.Weight); if (weight == null) return;
        var categoryNames = string.Join(", ", MenuRepository.Categories().Select(x => x.Name));
        var categoryName = Ask("Категория (точное название из списка: " + categoryNames + ")", SelectedDishCategory?.Name ?? ""); if (categoryName == null) return;
        var category = MenuRepository.Categories().FirstOrDefault(x => string.Equals(x.Name, categoryName.Trim(), StringComparison.CurrentCultureIgnoreCase)); if (category == null) { Info("Указанная категория не найдена."); return; }
        var photo = Ask("Путь к фотографии (пусто — без фото)", d.PhotoPath ?? ""); if (photo == null) return;
        try { EnsureInitialized(); MenuRepository.UpdateDish(_user!, d.Id, category.Id, name, price, weight, string.IsNullOrWhiteSpace(photo) ? null : photo); ReloadAll(); SetStatus("Блюдо изменено.", true); } catch (Exception ex) { Error(ex); SetStatus(ex.Message, false); }
    }

    private void UploadDishPhoto_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDish is not { } dish) { Info("Сначала выберите блюдо."); return; }
        var picker = new OpenFileDialog { Title = "Выберите фотографию блюда", Filter = "Изображения|*.png;*.jpg;*.jpeg;*.webp;*.bmp", CheckFileExists = true };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var preview = new BitmapImage(); preview.BeginInit(); preview.CacheOption = BitmapCacheOption.OnLoad; preview.UriSource = new Uri(picker.FileName, UriKind.Absolute); preview.EndInit(); preview.Freeze();
            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock { Text = "Предпросмотр фотографии блюда: " + dish.Name, FontSize = 18, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) });
            panel.Children.Add(new Image { Source = preview, Stretch = System.Windows.Media.Stretch.Uniform, MaxWidth = 620, MaxHeight = 440, Margin = new Thickness(12) });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "ОТМЕНА", MinWidth = 130, Margin = new Thickness(5) };
            var confirm = new Button { Content = "СОХРАНИТЬ ФОТОГРАФИЮ", MinWidth = 230, Margin = new Thickness(5), IsDefault = true };
            actions.Children.Add(cancel); actions.Children.Add(confirm); panel.Children.Add(actions);
            var dialog = DialogWindow("Фотография блюда", panel, 720, 600); dialog.Owner = Window.GetWindow(this);
            cancel.Click += (_, _) => dialog.DialogResult = false; confirm.Click += (_, _) => dialog.DialogResult = true;
            if (dialog.ShowDialog() != true) return;
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeniksBagan", "MenuImages"); Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, Guid.NewGuid().ToString("N") + Path.GetExtension(picker.FileName).ToLowerInvariant()); File.Copy(picker.FileName, target, false);
            EnsureInitialized(); var category = SelectedDishCategory ?? throw new InvalidOperationException("Категория блюда не выбрана.");
            MenuRepository.UpdateDish(_user!, dish.Id, category.Id, dish.Name, dish.Price, dish.Weight, target);
            RefreshDishes(); DishesList.SelectedItem = MenuRepository.Dishes(category.Id).FirstOrDefault(x => x.Id == dish.Id); RefreshDetails(); SetStatus("Фотография блюда сохранена.", true);
        }
        catch (Exception ex) { Error(ex); SetStatus("Не удалось загрузить фотографию: " + ex.Message, false); }
    }

    private void DeleteDish_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDish is not { } d) { Info("Выберите блюдо."); return; }
        var password = ConfirmDelete($"Удалить блюдо «{d.Name}»?"); if (password == null) return;
        try { EnsureInitialized(); MenuRepository.DeactivateDish(_user!, d.Id, password); ReloadAll(); SetStatus("Блюдо архивировано.", true); } catch (Exception ex) { Error(ex); SetStatus(ex.Message, false); }
    }

    private void NewModifier_Click(object sender, RoutedEventArgs e) => SaveModifier(null);
    private void EditModifier_Click(object sender, RoutedEventArgs e) { if (SelectedModifier is not { } m) { Info("Выберите модификатор."); return; } SaveModifier(m); }

    private void SaveModifier(MenuModifier? existing)
    {
        var name = Ask("Название модификатора", existing?.Name ?? ""); if (string.IsNullOrWhiteSpace(name)) return;
        var priceText = Ask("Цена модификатора, ₽", existing?.Price.ToString(CultureInfo.CurrentCulture) ?? "0"); if (!decimal.TryParse(priceText, NumberStyles.Number, CultureInfo.CurrentCulture, out var price) || price < 0) { Info("Введите корректную неотрицательную цену."); return; }
        try { EnsureInitialized(); MenuRepository.SaveModifier(_user!, existing?.Id, name, price); ReloadAll(); SetStatus(existing == null ? "Модификатор создан." : "Модификатор изменён.", true); } catch (Exception ex) { Error(ex); SetStatus(ex.Message, false); }
    }

    private void DeleteModifier_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedModifier is not { } m) { Info("Выберите модификатор."); return; }
        var password = ConfirmDelete($"Удалить модификатор «{m.Name}» из доступного каталога?"); if (password == null) return;
        try { EnsureInitialized(); MenuRepository.DeactivateModifier(_user!, m.Id, password); ReloadAll(); SetStatus("Модификатор архивирован.", true); } catch (Exception ex) { Error(ex); SetStatus(ex.Message, false); }
    }

    private void AssignModifiers_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDish is not { } dish) { Info("Выберите блюдо."); return; }
        var all = MenuRepository.AllModifiers(); if (all.Count == 0) { Info("Сначала создайте модификаторы в каталоге."); return; }
        var selected = MenuRepository.DishModifierIds(dish.Id).ToHashSet();
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = $"Модификаторы блюда «{dish.Name}»", FontSize = 20, Margin = new Thickness(4,4,4,12) });
        var checks = new List<(CheckBox Box, MenuModifier Modifier)>();
        foreach (var m in all) { var cb = new CheckBox { Content = $"{m.Name}  +{m.Price:0.00} ₽", IsChecked = selected.Contains(m.Id), Margin = new Thickness(7), FontSize = 16 }; checks.Add((cb, m)); panel.Children.Add(cb); }
        var ok = new Button { Content = "СОХРАНИТЬ НАБОР", IsDefault = true, Margin = new Thickness(4,16,4,4) }; var dialog = DialogWindow("Набор модификаторов", panel, 460, 560); ok.Click += (_, _) => dialog.DialogResult = true; panel.Children.Add(ok);
        if (dialog.ShowDialog() != true) return;
        try { EnsureInitialized(); MenuRepository.SetDishModifiers(_user!, dish.Id, checks.Where(x => x.Box.IsChecked == true).Select(x => x.Modifier.Id).ToArray()); SetStatus("Набор модификаторов блюда сохранён.", true); } catch (Exception ex) { Error(ex); SetStatus(ex.Message, false); }
    }

    private string? ConfirmDelete(string message)
    {
        var panel = new StackPanel { Margin = new Thickness(18) }; panel.Children.Add(new TextBlock { Text = message + "\nВведите пароль администратора:", TextWrapping = TextWrapping.Wrap, FontSize = 16 });
        var password = new PasswordBox { Margin = new Thickness(4,12,4,12), Padding = new Thickness(8) }; panel.Children.Add(password);
        var ok = new Button { Content = "ПОДТВЕРДИТЬ УДАЛЕНИЕ", IsDefault = true }; var dialog = DialogWindow("Подтверждение администратора", panel, 440, 210); ok.Click += (_, _) => dialog.DialogResult = true; panel.Children.Add(ok); return dialog.ShowDialog() == true ? password.Password : null;
    }

    private static string? Ask(string title, string initial = "")
    {
        var panel = new StackPanel { Margin = new Thickness(16) }; panel.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = 16 });
        var input = new TextBox { Text = initial, Margin = new Thickness(4,12,4,12), Padding = new Thickness(8) }; panel.Children.Add(input);
        var ok = new Button { Content = "СОХРАНИТЬ", IsDefault = true }; var dialog = DialogWindow(title, panel, 500, 220); ok.Click += (_, _) => dialog.DialogResult = true; panel.Children.Add(ok); return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private static Window DialogWindow(string title, UIElement content, double width, double height) =>
        new() { Title = title, Width = width, Height = height, Content = content, Style = new Style(typeof(Window)), WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, Background = System.Windows.Media.Brushes.Black, Foreground = System.Windows.Media.Brushes.White };

    private static string? ChooseAndCopyPhoto()
    {
        var picker = new OpenFileDialog { Title = "Выберите фотографию", Filter = "Изображения|*.png;*.jpg;*.jpeg;*.webp;*.bmp" }; if (picker.ShowDialog() != true) return null;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeniksBagan", "MenuImages"); Directory.CreateDirectory(dir);
        var extension = Path.GetExtension(picker.FileName).ToLowerInvariant(); var target = Path.Combine(dir, Guid.NewGuid().ToString("N") + extension); File.Copy(picker.FileName, target); return target;
    }

    private static void Info(string message) => MessageBox.Show(message, "Феникс-Баган", MessageBoxButton.OK, MessageBoxImage.Information);
    private static void Error(Exception ex) => MessageBox.Show(ex.Message, "Ошибка операции", MessageBoxButton.OK, MessageBoxImage.Error);
}
