using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace FeniksBagan.Views;

/// <summary>
/// Загружает исходные фотографии блюд с достаточным разрешением для карточек меню.
/// Не уменьшает маленькие оригиналы и не изменяет сами файлы.
/// </summary>
public sealed class MenuPhotoConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path))
            return DependencyProperty.UnsetValue;

        try
        {
            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                return DependencyProperty.UnsetValue;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 1200;
            image.UriSource = new Uri(fullPath, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            // Отсутствующее или повреждённое фото не должно ломать меню заказа.
            return DependencyProperty.UnsetValue;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
