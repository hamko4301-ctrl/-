using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FeniksBagan.Data;

namespace FeniksBagan.Views.Settings;

public sealed class LoyaltyStatusEventArgs : EventArgs
{
    public LoyaltyStatusEventArgs(string message, bool isSuccess) { Message = message; IsSuccess = isSuccess; }
    public string Message { get; }
    public bool IsSuccess { get; }
}

public partial class LoyaltySettingsControl : UserControl
{
    private AppUser? _user;
    private bool _loading;

    public LoyaltySettingsControl() { InitializeComponent(); }

    public event EventHandler<LoyaltyStatusEventArgs>? StatusChanged;
    public event EventHandler? DirtyChanged;
    public bool IsDirty { get; private set; }

    public void Initialize(AppUser user)
    {
        RoleAccess.Require(user, "Administrator");
        _user = user;
        LoadSettings();
        AttachDirtyTracking();
    }

    private void LoadSettings()
    {
        if (_user is null) return;
        RoleAccess.Require(_user, "Administrator");
        _loading = true;
        var s = LoyaltyRepository.GetSettings();
        SystemEnabledBox.IsChecked = s.SystemEnabled;
        WelcomeEnabledBox.IsChecked = s.WelcomeEnabled;
        WelcomePercentBox.Text = Format(s.WelcomePercent);
        LoyaltyEnabledBox.IsChecked = s.LoyaltyEnabled;
        LoyaltyThresholdBox.Text = Format(s.LoyaltyThreshold);
        LoyaltyInitialPercentBox.Text = Format(s.LoyaltyInitialPercent);
        LoyaltyStepSpendBox.Text = Format(s.LoyaltyStepSpend);
        LoyaltyStepPercentBox.Text = Format(s.LoyaltyStepPercent);
        BirthdayEnabledBox.IsChecked = s.BirthdayEnabled;
        BirthdayPercentBox.Text = Format(s.BirthdayPercent);
        BirthdayWindowDaysBox.Text = LoyaltyRepository.FixedBirthdayWindowDays.ToString(CultureInfo.InvariantCulture);
        RollingDaysBox.Text = s.RollingDays.ToString(CultureInfo.InvariantCulture);
        MaximumPercentBox.Text = Format(s.MaximumPercent);
        _loading = false;
        SetDirty(false);
        UpdatePreview();
    }

    private void AttachDirtyTracking()
    {
        SystemEnabledBox.Checked += MarkDirty; SystemEnabledBox.Unchecked += MarkDirty;
        WelcomeEnabledBox.Checked += MarkDirty; WelcomeEnabledBox.Unchecked += MarkDirty;
        LoyaltyEnabledBox.Checked += MarkDirty; LoyaltyEnabledBox.Unchecked += MarkDirty;
        BirthdayEnabledBox.Checked += MarkDirty; BirthdayEnabledBox.Unchecked += MarkDirty;
        foreach (var box in new[] { WelcomePercentBox, LoyaltyThresholdBox, LoyaltyInitialPercentBox, LoyaltyStepSpendBox,
            LoyaltyStepPercentBox, BirthdayPercentBox, BirthdayWindowDaysBox, RollingDaysBox, MaximumPercentBox })
        {
            box.TextChanged += MarkDirty;
        }
        PreviewSpendBox.TextChanged += (_,_) => UpdatePreview();
        PreviewSubtotalBox.TextChanged += (_,_) => UpdatePreview();
        PreviewWelcomeBox.Checked += (_,_) => UpdatePreview();
        PreviewWelcomeBox.Unchecked += (_,_) => UpdatePreview();
        PreviewBirthdayBox.Checked += (_,_) => UpdatePreview();
        PreviewBirthdayBox.Unchecked += (_,_) => UpdatePreview();
    }

    private void MarkDirty(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SetDirty(true);
        UpdatePreview();
    }

    private void MarkDirty(object? sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        SetDirty(true);
        UpdatePreview();
    }

    private void SetDirty(bool value)
    {
        if (IsDirty == value) return;
        IsDirty = value;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool TrySave(bool showStatus = true)
    {
        if (_user is null) return false;
        try
        {
            RoleAccess.Require(_user, "Administrator");
            var settings = ReadSettings();
            LoyaltyRepository.ValidateSettings(settings);
            SettingsRepository.Save(LoyaltyRepository.SettingsValues(settings));
            SetDirty(false);
            StatusChanged?.Invoke(this, new LoyaltyStatusEventArgs("Параметры лояльности сохранены.", true));
            if (showStatus) UpdatePreview();
            return true;
        }
        catch (Exception ex)
        {
            var message = ex is UnauthorizedAccessException
                ? ex.Message
                : "Некорректные параметры лояльности: " + ex.Message;
            StatusChanged?.Invoke(this, new LoyaltyStatusEventArgs(message, false));
            if (showStatus) MessageBox.Show(message, "Лояльность", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => TrySave();

    private LoyaltySettings ReadSettings()
    {
        if (!TryMoney(WelcomePercentBox.Text, out var welcome) || !TryMoney(LoyaltyThresholdBox.Text, out var threshold) ||
            !TryMoney(LoyaltyInitialPercentBox.Text, out var initial) || !TryMoney(LoyaltyStepSpendBox.Text, out var stepSpend) ||
            !TryMoney(LoyaltyStepPercentBox.Text, out var stepPercent) || !TryMoney(BirthdayPercentBox.Text, out var birthday) ||
            !TryMoney(MaximumPercentBox.Text, out var maximum))
            throw new FormatException("Введите корректные числовые значения.");
        if (!int.TryParse(BirthdayWindowDaysBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var birthdayWindow) ||
            !int.TryParse(RollingDaysBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rollingDays))
            throw new FormatException("Периоды должны быть целыми числами.");
        return new LoyaltySettings(
            SystemEnabledBox.IsChecked == true,
            WelcomeEnabledBox.IsChecked == true,
            welcome,
            LoyaltyEnabledBox.IsChecked == true,
            threshold,
            initial,
            stepSpend,
            stepPercent,
            BirthdayEnabledBox.IsChecked == true,
            birthday,
            birthdayWindow,
            rollingDays,
            maximum);
    }

    private void Preview_Click(object sender, RoutedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        try
        {
            var settings = ReadSettings();
            LoyaltyRepository.ValidateSettings(settings);
            if (!TryMoney(PreviewSpendBox.Text, out var spend) || !TryMoney(PreviewSubtotalBox.Text, out var subtotal) || subtotal < 0m)
                throw new FormatException("Проверочные суммы должны быть неотрицательными числами.");
            var result = LoyaltyRepository.CalculatePreview(settings, subtotal, spend,
                PreviewWelcomeBox.IsChecked == true, PreviewBirthdayBox.IsChecked == true);
            PreviewText.Text = $"Итоговая скидка: {result.TotalPercent:0.##}% · Сумма: {result.Amount:0.00} ₽\n" +
                (result.Details == "Скидки не начислены" ? result.Details : result.Details);
        }
        catch (Exception ex)
        {
            PreviewText.Text = ex.Message;
        }
    }

    private static bool TryMoney(string text, out decimal value)
    {
        var normalized = text.Trim().Replace(',', '.').Replace(" ", "");
        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    private static string Format(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
