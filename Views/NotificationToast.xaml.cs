using System.Windows;
using System.Windows.Threading;

namespace FeniksBagan.Views;

public partial class NotificationToast : Window
{
    private readonly DispatcherTimer _timer;
    public NotificationToast(string title, string message)
    {
        InitializeComponent();
        TitleText.Text = title;
        BodyText.Text = message;
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 22;
        Top = area.Bottom - Height - 22;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _timer.Tick += (_, _) => { _timer.Stop(); Close(); };
        Loaded += (_, _) =>
        {
            Opacity = 0;
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(180)
            });
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
