using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace Cinemateca;

public class ImageConverter : IValueConverter
{
    public int DecodeWidth { get; set; } = 340;
    static readonly ConcurrentDictionary<string, BitmapImage> Cache = new();

    public static BitmapImage? Load(string? path, int width = 340)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}|{width}";
            if (Cache.TryGetValue(key, out var c)) return c;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.DecodePixelWidth = width;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            Cache[key] = bi;
            return bi;
        }
        catch { return null; }
    }

    public static void ClearCache() => Cache.Clear();

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) => Load(value as string, DecodeWidth);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class BoolToVis : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class NullToVis : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isNull = value == null || (value is string s && s.Length == 0);
        return isNull ^ Invert ? Visibility.Collapsed : Visibility.Visible;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class ProgressToWidth : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (value is double d ? d : 0) * double.Parse(parameter?.ToString() ?? "100", CultureInfo.InvariantCulture);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class StatusVis : IValueConverter
{
    public static readonly StatusVis Completed = new() { Target = Cinemateca.Core.DownloadStatus.Completed };
    public Cinemateca.Core.DownloadStatus Target { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Cinemateca.Core.DownloadStatus s && s == Target ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
