using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HandyPaperForces.Views;

public partial class SignatureWindow : Window
{
    public byte[]? SignatureImage { get; private set; }
    public string SignedByName { get; private set; } = "";

    public SignatureWindow(string defaultSignedBy)
    {
        InitializeComponent();
        SignedByBox.Text = defaultSignedBy;
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas.Strokes.Count > 0)
            Canvas.Strokes.RemoveAt(Canvas.Strokes.Count - 1);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        Canvas.Strokes.Clear();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas.Strokes.Count == 0)
        {
            MessageBox.Show("Please sign before saving.", "No signature", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        const int scale = 3; // 288 DPI for crisp high-DPI and printed PDF signatures
        var width = Math.Max(1, (int)Canvas.ActualWidth);
        var height = Math.Max(1, (int)Canvas.ActualHeight);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            foreach (var stroke in Canvas.Strokes)
            {
                var copy = stroke.Clone();
                copy.DrawingAttributes.Color = Colors.Black;
                copy.Draw(dc);
            }
        }
        var rtb = new RenderTargetBitmap(width * scale, height * scale, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(dv);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        SignatureImage = ms.ToArray();
        SignedByName = SignedByBox.Text.Trim();

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
