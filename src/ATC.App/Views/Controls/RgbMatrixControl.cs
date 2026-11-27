using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ATC.App.Views.Controls;

/// <summary>
/// Pure native WPF DrawingContext RGB matrix painter producing tightly packed RGB888 frames.
/// </summary>
public sealed class RgbMatrixControl : FrameworkElement
{
    private int _rows = 6;
    private int _cols = 21;
    private Color[,] _cells;
    private bool _isDragging;

    public Color BrushColor { get; set; } = Color.FromRgb(96, 205, 255);
    public double Brightness { get; set; } = 1.0;

    public RgbMatrixControl()
    {
        _cells = new Color[_rows, _cols];
        MinHeight = 170;
        FillRainbow();
    }

    public int Rows => _rows;
    public int Columns => _cols;

    public void Configure(int rows, int cols)
    {
        _rows = Math.Max(1, rows);
        _cols = Math.Max(1, cols);
        _cells = new Color[_rows, _cols];
        FillRainbow();
    }

    public void FillRainbow()
    {
        for (int r = 0; r < _rows; r++)
        {
            for (int c = 0; c < _cols; c++)
            {
                double hue = ((double)c / Math.Max(1, _cols) + r * 0.08) % 1.0;
                _cells[r, c] = FromHsv(hue, 0.9, 1.0);
            }
        }
        InvalidateVisual();
    }

    public void FillSolid(Color color)
    {
        for (int r = 0; r < _rows; r++)
            for (int c = 0; c < _cols; c++)
                _cells[r, c] = color;
        InvalidateVisual();
    }

    public void ClearAll() => FillSolid(Color.FromRgb(0, 0, 0));

    public byte[] BuildRgb888Bytes()
    {
        var scale = Math.Clamp(Brightness, 0.0, 1.0);
        var buf = new byte[_rows * _cols * 3];
        int idx = 0;
        for (int r = 0; r < _rows; r++)
        {
            for (int c = 0; c < _cols; c++)
            {
                var col = _cells[r, c];
                buf[idx++] = (byte)(col.R * scale);
                buf[idx++] = (byte)(col.G * scale);
                buf[idx++] = (byte)(col.B * scale);
            }
        }
        return buf;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _isDragging = true;
        CaptureMouse();
        PaintAt(e.GetPosition(this));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_isDragging)
        {
            PaintAt(e.GetPosition(this));
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _isDragging = false;
        ReleaseMouseCapture();
    }

    private void PaintAt(Point p)
    {
        const double margin = 8;
        double w = Math.Max(1, ActualWidth - margin * 2);
        double h = Math.Max(1, ActualHeight - margin * 2);
        int c = (int)((p.X - margin) / (w / _cols));
        int r = (int)((p.Y - margin) / (h / _rows));
        if (r >= 0 && r < _rows && c >= 0 && c < _cols)
        {
            _cells[r, c] = BrushColor;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var bg = new SolidColorBrush(Color.FromRgb(16, 18, 24));
        var borderPen = new Pen(new SolidColorBrush(Color.FromRgb(56, 60, 72)), 1);
        dc.DrawRoundedRectangle(bg, borderPen, new Rect(0, 0, ActualWidth, ActualHeight), 8, 8);

        const double margin = 8;
        double availW = Math.Max(1, ActualWidth - margin * 2);
        double availH = Math.Max(1, ActualHeight - margin * 2);
        double cellW = availW / _cols;
        double cellH = availH / _rows;
        double pad = Math.Min(3.0, Math.Min(cellW, cellH) * 0.16);
        double scale = Math.Clamp(Brightness, 0.0, 1.0);

        for (int r = 0; r < _rows; r++)
        {
            for (int c = 0; c < _cols; c++)
            {
                var baseCol = _cells[r, c];
                var shown = Color.FromRgb(
                    (byte)(baseCol.R * scale),
                    (byte)(baseCol.G * scale),
                    (byte)(baseCol.B * scale));
                var rect = new Rect(
                    margin + c * cellW + pad,
                    margin + r * cellH + pad,
                    Math.Max(2, cellW - pad * 2),
                    Math.Max(2, cellH - pad * 2));
                dc.DrawRoundedRectangle(new SolidColorBrush(shown), borderPen, rect, 3, 3);
            }
        }
    }

    private static Color FromHsv(double hue, double sat, double val)
    {
        double h = hue * 6.0;
        int i = (int)Math.Floor(h);
        double f = h - i;
        double p = val * (1 - sat);
        double q = val * (1 - sat * f);
        double t = val * (1 - sat * (1 - f));
        (double r, double g, double b) = (i % 6) switch
        {
            0 => (val, t, p),
            1 => (q, val, p),
            2 => (p, val, t),
            3 => (p, q, val),
            4 => (t, p, val),
            _ => (val, p, q),
        };
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }
}
