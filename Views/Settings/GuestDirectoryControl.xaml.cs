using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;

namespace FeniksBagan.Views.Settings;

public partial class GuestDirectoryControl : UserControl
{
    private AppUser? _user;
    private sealed class GuestOrderCard
    {
        public string Number { get; init; } = "";
        public string Sum { get; init; } = "";
        public string Status { get; init; } = "";
    }
    private sealed class GuestCard
    {
        public long Id { get; init; }
        public Guest Guest { get; init; } = null!;
        public string FullName { get; init; } = "";
        public string Phone { get; init; } = "";
        public int OrdersCount { get; init; }
        public string TotalSpent { get; init; } = "";
        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public List<GuestOrderCard> Orders { get; init; } = new();
    }

    public GuestDirectoryControl() => InitializeComponent();

    public void Initialize(AppUser user)
    {
        RoleAccess.Require(user, "Administrator");
        _user = user;
        RefreshGuests();
    }

    private void RefreshGuests(long? selectedId = null)
    {
        var expanded = (GuestsGrid.ItemsSource as IEnumerable<GuestCard>)?
            .Where(x => x.IsExpanded).Select(x => x.Id).ToHashSet() ?? new HashSet<long>();
        var rows = new List<GuestCard>();
        foreach (var guest in GuestRepository.All())
        {
            var stats = GuestManagementRepository.Stats(guest.Id);
            var orders = GuestManagementRepository.Orders(guest.Id)
                .Select(o => new GuestOrderCard
                {
                    Number = o.OrderNumber,
                    Sum = decimal.TryParse(o.TotalAmount, System.Globalization.NumberStyles.Number,
                        System.Globalization.CultureInfo.InvariantCulture, out var amount) ? amount.ToString("0.00") + " ₽" : o.TotalAmount,
                    Status = o.StatusDisplay
                }).ToList();
            rows.Add(new GuestCard
            {
                Id = guest.Id, Guest = guest, FullName = guest.FullName, Phone = guest.Phone, OrdersCount = stats.OrdersCount, TotalSpent = stats.TotalSpent.ToString("0.00") + " ₽",
                IsExpanded = expanded.Contains(guest.Id), Orders = orders
            });
        }
        GuestsGrid.ItemsSource = rows;
        if (selectedId.HasValue)
            GuestsGrid.SelectedItem = rows.FirstOrDefault(x => x.Id == selectedId.Value);
    }

    private void ToggleDetails_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: GuestCard row }) return;
        row.IsExpanded = !row.IsExpanded;
        GuestsGrid.Items.Refresh();
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new GuestEditorWindow(null) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) RefreshGuests(dialog.SavedGuestId);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (GuestsGrid.SelectedItem is not GuestCard row)
        {
            MessageBox.Show("Сначала выберите гостя.", "Редактирование гостя", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new GuestEditorWindow(row.Guest) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) RefreshGuests(dialog.SavedGuestId);
    }
}