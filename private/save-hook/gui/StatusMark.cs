using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using HwpSaveHook.Launcher.Execution;

namespace HwpSaveHook.Gui;

/// <summary>안내·완료·주의·오류 그림. 색과 모양을 함께 바꿔 색을 구분하기 어려워도 알 수 있게 한다.</summary>
public sealed class StatusMark : FrameworkElement
{
    private readonly Path _path = new()
    {
        Width = 18,
        Height = 18,
        StrokeThickness = 1.6,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
    };

    private StatusKind _kind;

    public StatusMark()
    {
        AddVisualChild(_path);
        AddLogicalChild(_path);
        Kind = StatusKind.Info;
    }

    internal StatusKind Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            _path.SetResourceReference(Path.DataProperty, $"Mark{value}");
            _path.SetResourceReference(Shape.StrokeProperty, $"Status{value}Mark");
        }
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _path;

    protected override Size MeasureOverride(Size availableSize)
    {
        _path.Measure(availableSize);
        return _path.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _path.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
