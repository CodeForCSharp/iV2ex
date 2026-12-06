using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using iV2EX.GetData;
using iV2EX.Util;

namespace iV2EX.Controls
{
    public sealed partial class AvatarImage : UserControl
    {
        private string _currentUrl;

        public static readonly DependencyProperty ImageUrlProperty =
            DependencyProperty.Register(
                nameof(ImageUrl),
                typeof(string),
                typeof(AvatarImage),
                new PropertyMetadata(null, OnImageUrlChanged));

        public static readonly DependencyProperty AvatarSizeProperty =
            DependencyProperty.Register(
                nameof(AvatarSize),
                typeof(double),
                typeof(AvatarImage),
                new PropertyMetadata(40d, OnAvatarSizeChanged));

        public AvatarImage()
        {
            InitializeComponent();
            UpdateSizeVisuals(AvatarSize);
        }

        public string ImageUrl
        {
            get => (string)GetValue(ImageUrlProperty);
            set => SetValue(ImageUrlProperty, value);
        }

        public double AvatarSize
        {
            get => (double)GetValue(AvatarSizeProperty);
            set => SetValue(AvatarSizeProperty, value);
        }

        private static void OnAvatarSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AvatarImage control && e.NewValue is double size)
                control.UpdateSizeVisuals(size);
        }

        private static void OnImageUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AvatarImage control)
                _ = control.LoadAvatarAsync(e.NewValue as string);
        }

        private void UpdateSizeVisuals(double size)
        {
            if (size <= 0) return;
            AvatarBorder.Width = size;
            AvatarBorder.Height = size;
            AvatarBorder.CornerRadius = new CornerRadius(size / 2.0);
            PlaceholderIcon.FontSize = Math.Max(12, size * 0.42);
        }

        private static string NormalizeUrl(string rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return null;
            var url = rawUrl.Trim();
            if (url.StartsWith("//"))
                return "https:" + url;
            if (url.StartsWith("/"))
                return ApiClient.Host + url;
            return url;
        }

        private async Task LoadAvatarAsync(string rawUrl)
        {
            var normalizedUrl = NormalizeUrl(rawUrl);
            if (normalizedUrl == _currentUrl && AvatarImg.Source != null)
                return;

            _currentUrl = normalizedUrl;

            AvatarImg.Source = null;
            PlaceholderIcon.Visibility = Visibility.Visible;

            if (string.IsNullOrEmpty(normalizedUrl) || !Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var uri))
                return;

            if (uri.Scheme == "ms-appx")
            {
                AvatarImg.Source = new BitmapImage(uri);
                PlaceholderIcon.Visibility = Visibility.Collapsed;
                return;
            }

            var bytes = await ImageBytesCache.GetOrDownloadAsync(normalizedUrl);
            if (_currentUrl != normalizedUrl || bytes == null)
                return;

            try
            {
                var decodeWidth = AvatarSize > 0 ? (int)Math.Ceiling(AvatarSize) : 0;
                var source = await GetBitmapFromUrl.GetBitmapFromBytes(bytes, decodeWidth);
                if (_currentUrl != normalizedUrl || source == null)
                    return;

                AvatarImg.Source = source;
                PlaceholderIcon.Visibility = Visibility.Collapsed;
            }
            catch
            {
                if (_currentUrl == normalizedUrl)
                {
                    AvatarImg.Source = null;
                    PlaceholderIcon.Visibility = Visibility.Visible;
                }
            }
        }
    }
}
