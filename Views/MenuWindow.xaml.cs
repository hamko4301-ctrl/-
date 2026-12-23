using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FeniksBagan.Data;

namespace FeniksBagan.Views;

public partial class MenuWindow : Window
{
    private readonly long _draftId;
    private readonly AppUser _user;
    private readonly OrderEditSession? _editSession;
    private readonly List<OrderEditItemSnapshot> _editItems = new();
    private MenuCategory? _category;
    private bool _loadingComment;
    private bool _confirmationOpen;
    private bool _finalizing;
    private Point _categoryDragStartPoint;
    private int _categoryDragSourceIndex = -1;
    private bool _isCategoryDragging;
    private long _nextEditItemId = -1;
    public bool OrderCreated { get; private set; }

    public MenuWindow(long draftId, AppUser user) : this(draftId, user, null) { }

    public MenuWindow(OrderEditSession session, AppUser user) : this(0, user, session) { }

    private MenuWindow(long draftId, AppUser user, OrderEditSession? session)
    {
        InitializeComponent();
        _draftId = draftId;
        _user = user;
        _editSession = session;
        if (_user.Role is not ("Administrator" or "Cashier"))
            FinalizeButton.Visibility = Visibility.Collapsed;
        if (_editSession is not null)
        {
            HeaderStatus.Text = $"Редактирование заказа № {_editSession.InitialSnapshot.OrderNumber}";
            _editItems.AddRange(_editSession.EditableValues.Items);
            _loadingComment = true;
            CommentBox.Text = _editSession.EditableValues.Comment ?? string.Empty;
            _loadingComment = false;
        }
        else
        {
            EditInfoButton.Visibility = Visibility.Collapsed;
            _loadingComment = true;
            CommentBox.Text = DraftRepository.GetComment(_user.Id, _draftId);
            _loadingComment = false;
        }
        LoadCategories();
        RefreshBasket();
    }

    private bool IsEditing => _editSession is not null;

    private void LoadCategories(long? selectedCategoryId = null)
    {
        var categories = MenuRepository.Categories();
        CategoriesList.ItemsSource = categories;
        var selectedIndex = selectedCategoryId.HasValue
            ? categories.FindIndex(x => x.Id == selectedCategoryId.Value) : -1;
        if (selectedIndex >= 0) CategoriesList.SelectedIndex = selectedIndex;
        else if (CategoriesList.Items.Count > 0) CategoriesList.SelectedIndex = 0;
        else DishesItems.ItemsSource = null;
    }

    private void Categories_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _categoryDragStartPoint = e.GetPosition(CategoriesList);
        _categoryDragSourceIndex = GetCategoryIndexAt(_categoryDragStartPoint);
        _isCategoryDragging = false;
    }

    private void Categories_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _categoryDragSourceIndex < 0) return;
        var current = e.GetPosition(CategoriesList);
        if (!_isCategoryDragging &&
            (Math.Abs(current.X - _categoryDragStartPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
             Math.Abs(current.Y - _categoryDragStartPoint.Y) >= SystemParameters.MinimumVerticalDragDistance))
        {
            _isCategoryDragging = true;
            CategoriesList.Cursor = Cursors.SizeAll;
        }
    }

    private void Categories_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var sourceIndex = _categoryDragSourceIndex;
        var targetIndex = _isCategoryDragging ? GetCategoryIndexAt(e.GetPosition(CategoriesList)) : -1;
        _categoryDragSourceIndex = -1;
        _isCategoryDragging = false;
        CategoriesList.Cursor = Cursors.Hand;
        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex) return;

        var categories = CategoriesList.ItemsSource as List<MenuCategory>;
        if (categories is null || sourceIndex >= categories.Count || targetIndex >= categories.Count) return;
        var selectedId = (CategoriesList.SelectedItem as MenuCategory)?.Id;
        var dragged = categories[sourceIndex];
        var target = categories[targetIndex];
        try
        {
            MenuRepository.SwapCategoryOrder(dragged.Id, target.Id);
            LoadCategories(selectedId);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось переставить категории местами.\\n\\n" + ex.Message,
                "Порядок категорий", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private int GetCategoryIndexAt(Point point)
    {
        var element = CategoriesList.InputHitTest(point) as DependencyObject;
        while (element is not null && element != CategoriesList)
        {
            if (element is ListBoxItem item)
                return CategoriesList.ItemContainerGenerator.IndexFromContainer(item);
            element = VisualTreeHelper.GetParent(element);
        }
        return -1;
    }

    private void Category_Changed(object sender, SelectionChangedEventArgs e)
    {
        _category = CategoriesList.SelectedItem as MenuCategory;
        DishesItems.ItemsSource = _category == null ? null : MenuRepository.Dishes(_category.Id);
    }

    private void DishCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement card || card.Tag is not MenuDish) return;
        e.Handled = true;
        AddToBasket_Click(new Button { Tag = card.Tag }, new RoutedEventArgs());
    }

    private void AddToBasket_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not MenuDish dish) return;
        var available = MenuRepository.Modifiers(dish.Id);
        var chosen = new List<MenuModifier>();
        if (available.Count > 0)
        {
            var w = new Window
            {
                Style = new Style(typeof(Window)),
                Title = "Модификаторы",
                Width = 520,
                Height = 420,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = System.Windows.Media.Brushes.Black,
                Foreground = System.Windows.Media.Brushes.White
            };
            var stack = new StackPanel { Margin = new Thickness(18) };
            stack.Children.Add(new TextBlock { Text = dish.Name, FontSize = 16.5, FontWeight = FontWeights.Bold, Margin = new Thickness(4, 4, 4, 14) });
            var checks = new List<(CheckBox box, MenuModifier mod)>();
            foreach (var m in available)
            {
                var cb = new CheckBox { Content = $"{m.Name}  +{m.Price:0.00} ₽", Margin = new Thickness(10), FontSize = 13.5, Foreground = System.Windows.Media.Brushes.White };
                checks.Add((cb, m)); stack.Children.Add(cb);
            }
            var confirm = new Button { Content = "✓  ПОДТВЕРДИТЬ", Margin = new Thickness(5, 18, 5, 5), Height = 54, FontSize = 15, Foreground = System.Windows.Media.Brushes.White, Background = new System.Windows.Media.LinearGradientBrush(System.Windows.Media.Colors.Red, System.Windows.Media.Color.FromRgb(55, 0, 5), 90) };
            confirm.Click += (_, _) => { chosen = checks.Where(x => x.box.IsChecked == true).Select(x => x.mod).ToList(); w.DialogResult = true; };
            stack.Children.Add(confirm); w.Content = new ScrollViewer { Content = stack };
            if (w.ShowDialog() != true) return;
        }

        if (IsEditing)
        {
            _editItems.Add(new OrderEditItemSnapshot(_nextEditItemId--, dish.Id, dish.Name, dish.Weight, dish.PhotoPath, 1,
                dish.Price, chosen.Sum(x => x.Price), decimal.Round(dish.Price + chosen.Sum(x => x.Price), 2),
                chosen.Select(x => new OrderEditModifierSnapshot(x.Id, x.Name, x.Price)).ToList()));
            RefreshBasket();
        }
        else
        {
            MenuRepository.AddBasketItem(_draftId, dish, chosen);
            RefreshBasket();
        }
    }

    private List<BasketLine> EditBasket()
    {
        return _editItems.Select(x => new BasketLine(x.Id, x.Name, x.BasePrice, x.Weight, x.Quantity, x.ModifiersTotal,
            string.Join("; ", x.Modifiers.Select(m => $"{m.Name} +{m.Price:0.00}")), x.PhotoPath)).ToList();
    }

    private void RefreshBasket()
    {
        var lines = IsEditing ? EditBasket() : MenuRepository.Basket(_draftId);
        BasketItems.ItemsSource = lines;
        BasketCount.Text = $"Блюд: {lines.Sum(x => x.Quantity)}";
        var subtotal = lines.Sum(x => x.LineTotal);
        var guestId = IsEditing ? _editSession!.EditableValues.GuestId : DraftRepository.GetGuestId(_user.Id, _draftId);
        var discount = LoyaltyRepository.Calculate(guestId, subtotal);
        if (!IsEditing) DraftRepository.SaveDiscountSnapshot(_user.Id, _draftId, subtotal, discount);
        var delivery = IsEditing ? null : DraftRepository.GetById(_user.Id, _draftId);
        var editValues = IsEditing ? _editSession!.EditableValues : null;
        var deliveryFee = IsEditing
            ? editValues!.DeliveryFee
            : delivery?.PickupType == "Delivery" && DeliveryRepository.GetDraftDelivery(_draftId)?.IsComplete == true
                ? DeliveryRepository.GetDraftDelivery(_draftId)!.Fee : 0m;
        BasketSubtotal.Text = $"Стоимость блюд: {subtotal:0.00} ₽";
        BasketDiscount.Text = discount.Amount > 0 ? $"Скидка {discount.TotalPercent:0}%: −{discount.Amount:0.00} ₽" : "Скидка: 0,00 ₽";
        BasketDiscountDetails.Text = discount.Details;
        BasketDelivery.Text = IsEditing
            ? (editValues!.PickupType == "Delivery" ? $"Доставка: {editValues.DeliveryArea} · {editValues.DeliveryAddress} · {deliveryFee:0.00} ₽" : "Самовывоз · доставка: 0,00 ₽")
            : delivery?.PickupType == "Delivery" ? "Доставка" : "Самовывоз · доставка: 0,00 ₽";
        BasketTotal.Text = $"К оплате: {discount.FinalTotal(subtotal) + deliveryFee:0.00} ₽";
    }

    private void Plus_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not long id) return;
        if (IsEditing)
        {
            var index = _editItems.FindIndex(x => x.Id == id);
            if (index >= 0) _editItems[index] = _editItems[index] with { Quantity = _editItems[index].Quantity + 1 };
        }
        else MenuRepository.ChangeQuantity(id, 1);
        RefreshBasket();
    }

    private void Minus_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not long id) return;
        if (IsEditing)
        {
            var index = _editItems.FindIndex(x => x.Id == id);
            if (index >= 0)
            {
                var item = _editItems[index];
                if (item.Quantity <= 1) _editItems.RemoveAt(index);
                else _editItems[index] = item with { Quantity = item.Quantity - 1 };
            }
        }
        else
        {
            var line = MenuRepository.Basket(_draftId).FirstOrDefault(x => x.Id == id);
            if (line?.Quantity == 1) MenuRepository.RemoveLine(id); else MenuRepository.ChangeQuantity(id, -1);
        }
        RefreshBasket();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not long id) return;
        if (IsEditing) _editItems.RemoveAll(x => x.Id == id); else MenuRepository.RemoveLine(id);
        RefreshBasket();
    }

    private void Comment_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingComment) return;
        if (IsEditing)
        {
            var values = _editSession!.EditableValues with { Comment = CommentBox.Text };
            _editSession.UpdateEditableValues(values);
        }
        else DraftRepository.UpdateComment(_user.Id, _draftId, CommentBox.Text);
    }

    private void EditInfo_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditing) return;
        var dialog = new OrderEditInfoWindow(_user, _editSession!) { Owner = this };
        if (dialog.ShowDialog() == true) RefreshBasket();
    }

    private void Finalize_Click(object sender, RoutedEventArgs e)
    {
        if (_confirmationOpen || _finalizing) return;
        if (IsEditing && _editItems.Count == 0)
        {
            MessageBox.Show("Нельзя сохранить пустой заказ.", "Редактирование", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (IsEditing)
            _editSession!.UpdateEditableValues(_editSession.EditableValues with { Items = _editItems.ToList(), Comment = CommentBox.Text.Trim() });
        else
        {
            DraftRepository.UpdateComment(_user.Id, _draftId, CommentBox.Text);
            RefreshBasket();
        }

        _confirmationOpen = true;
        bool confirmed;
        try
        {
            var confirmation = new OrderConfirmationWindow(BuildConfirmationSummary()) { Owner = this };
            confirmed = confirmation.ShowDialog() == true;
        }
        finally { _confirmationOpen = false; }
        if (!confirmed) return;

        _finalizing = true;
        FinalizeButton.IsEnabled = false;
        try
        {
            if (IsEditing)
            {
                var result = ExistingOrderUpdateRepository.Update(_editSession!, _user);
                if (!result.Succeeded)
                {
                    _finalizing = false;
                    FinalizeButton.IsEnabled = true;
                    MessageBox.Show(result.Message, "Изменения не сохранены", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                OrderCreated = true;
                ReceiptPrintingRepository.PrintOrderAutomatically(_user, result.OrderId, "Kitchen");
                new NotificationToast("Заказ изменён", $"Заказ № {result.OrderId} обновлён. Итого: {result.Total:0.00} ₽").Show();
                DialogResult = true;
                return;
            }

            var finalized = OrderFinalizationRepository.FinalizeDraft(_user, _draftId, CommentBox.Text.Trim());
            OrderCreated = true;
            var printResult = ReceiptPrintingRepository.PrintOrderAutomatically(_user, finalized.Id, "Kitchen");
            var notificationText = $"Заказ № {finalized.OrderNumber} оформлен\nИтого: {finalized.Total:0.00} ₽ · Скидка: −{finalized.Discount:0.00} ₽";
            if (!string.IsNullOrWhiteSpace(printResult.Message)) notificationText += "\n" + printResult.Message;
            new NotificationToast("Заказ оформлен", notificationText).Show();
            DialogResult = true;
        }
        catch (Exception ex)
        {
            _finalizing = false;
            FinalizeButton.IsEnabled = true;
            MessageBox.Show(IsEditing ? "Изменения заказа не сохранены.\n\n" + ex.Message : "Не удалось оформить заказ. Черновик сохранён.\n\n" + ex.Message,
                "Ошибка оформления", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private OrderConfirmationSummary BuildConfirmationSummary()
    {
        if (IsEditing)
        {
            var values = _editSession!.EditableValues;
            var guest = GuestRepository.Search("").FirstOrDefault(x => x.Id == values.GuestId);
            var lines = EditBasket();
            var subtotal = lines.Sum(x => x.LineTotal);
            var discount = LoyaltyRepository.Calculate(values.GuestId, subtotal);
            return new OrderConfirmationSummary(_editSession.InitialSnapshot.OrderNumber, guest?.FullName ?? "", guest?.Phone,
                values.PickupType, values.PickupDate, values.PickupTime, values.DeliveryAddress,
                lines.Select(x => new OrderConfirmationItem(x.Name, x.ModifierSummary, x.Quantity, x.LineTotal)).ToList(),
                subtotal, discount.Amount, discount.Details, values.DeliveryFee,
                discount.FinalTotal(subtotal) + values.DeliveryFee, values.Comment, true);
        }

        var linesNew = MenuRepository.Basket(_draftId);
        var draft = DraftRepository.GetById(_user.Id, _draftId);
        var guestNew = draft?.GuestId is long guestId ? GuestRepository.Search("").FirstOrDefault(x => x.Id == guestId) : null;
        var deliveryNew = draft?.PickupType == "Delivery" ? DeliveryRepository.GetDraftDelivery(_draftId) : null;
        var subtotalNew = linesNew.Sum(x => x.LineTotal);
        var discountNew = LoyaltyRepository.Calculate(draft?.GuestId, subtotalNew);
        var feeNew = draft?.PickupType == "Delivery" && deliveryNew?.IsComplete == true ? deliveryNew.Fee : 0m;
        return new OrderConfirmationSummary(null, guestNew?.FullName ?? "", guestNew?.Phone, draft?.PickupType ?? "Pickup", draft?.PickupDate,
            draft?.PickupTime, deliveryNew?.Address, linesNew.Select(x => new OrderConfirmationItem(x.Name, x.ModifierSummary, x.Quantity, x.LineTotal)).ToList(),
            subtotalNew, discountNew.Amount, discountNew.Details, feeNew, discountNew.FinalTotal(subtotalNew) + feeNew,
            string.IsNullOrWhiteSpace(CommentBox.Text) ? null : CommentBox.Text.Trim());
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (IsEditing && !_editSession!.IsCompleted)
        {
            _editSession.Cancel();
        }
        Close();
    }
}
