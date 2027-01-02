using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiveScreenTranslator;

internal sealed class TranslationLayer : Window
{
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private Int32Rect _position;
    internal bool ExclusionRequested { get; }

    internal TranslationLayer(Window owner)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Focusable = false;
        IsHitTestVisible = false;
        Width = Height = 1;
        Content = _image;
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        ExclusionRequested = Desktop.ConfigureOverlay(handle);
    }

    internal void Present(BitmapSource label, Int32Rect position)
    {
        if (_image.Source != label)
            _image.Source = label;
        if (!IsVisible)
        {
            Show();
            Desktop.ConfigureOverlay(Desktop.Handle(this));
            _position = default;
        }
        if (_position == position)
            return;
        Desktop.Position(Desktop.Handle(this), position);
        _position = position;
    }
}
