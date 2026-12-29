using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>One of <see cref="Icons"/>, in the colour that text would have here.</summary>
internal sealed class Icon : Control
{
    private const double Grid = 24;

    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<double> SideProperty = AvaloniaProperty.Register<Icon, double>(nameof(Side), 16);

    static Icon()
    {
        AffectsRender<Icon>(DataProperty, TextElement.ForegroundProperty);
        AffectsMeasure<Icon>(SideProperty);
        VerticalAlignmentProperty.OverrideDefaultValue<Icon>(VerticalAlignment.Center);
        HorizontalAlignmentProperty.OverrideDefaultValue<Icon>(HorizontalAlignment.Center);
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    /// <summary>How wide and high it is.</summary>
    public double Side { get => GetValue(SideProperty); set => SetValue(SideProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        double side = LayoutHelper.RoundLayoutValue(Side, LayoutHelper.GetLayoutScale(this));
        return new(side, side);
    }

    public override void Render(DrawingContext context)
    {
        if (Data is not { } data)
            return;
        var pen = new Pen(TextElement.GetForeground(this), 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(Bounds.Width / Grid, Bounds.Height / Grid)))
            context.DrawGeometry(null, pen, data);
    }
}
