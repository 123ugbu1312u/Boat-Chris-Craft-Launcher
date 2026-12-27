using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

using BCCL.Core.App.Localization;
namespace BCCL;

public partial class MySlider
{
    public delegate void ChangeEventHandler(object sender, bool user);

    public delegate void PreviewChangeEventHandler(object sender, ModBase.RouteEventArgs e);

    // 自定义属性

    private int _Value;
    private bool changeByKey;

    // 拖动

    public Delegate? getHintText;

    // 基础

    public int Uuid = ModBase.GetUuid();

    public MySlider()
    {
        InitializeComponent();
        SizeChanged += RefreshWidth;
        MouseLeftButtonDown += DragStart;
        MouseLeftButtonUp += (_, e) =>
        {
            if (!ReferenceEquals(ModMain.dragControl, this)) return;
            DragTo(e.GetPosition(PanMain).X);
            if (ReferenceEquals(ModMain.dragControl, this)) DragStop();
        };
        LostMouseCapture += (_, _) => { if (ReferenceEquals(ModMain.dragControl, this)) DragStop(); };
        IsEnabledChanged += (_, _) => RefreshColor();
        MouseEnter += (_, _) => RefreshColor();
        MouseLeave += (_, _) => RefreshColor();
        MouseEnter += (_, _) => MySlider_MouseEnter();
        KeyDown += MySlider_KeyDown;
    }

    public int MaxValue
    {
        get => field;
        set
        {
            if (value == field)
                return;
            field = value;
            RefreshWidth(null, null);
        }
    } = 100;

    public int Value
    {
        get => _Value;
        set
        {
            try
            {
                value = (int)Math.Round(ModBase.MathClamp(value, 0d, MaxValue));
                if (_Value == value)
                    return;

                // 触发 Preview 事件，修改新值
                var oldValue = _Value;
                _Value = value;
                if (ModAnimation.AniControlEnabled == 0)
                {
                    var e = new ModBase.RouteEventArgs();
                    PreviewChange?.Invoke(this, e);
                    if (e.handled)
                    {
                        _Value = oldValue;
                        DragStop();
                        return;
                    }
                }

                if (!ReferenceEquals(ModMain.dragControl, this))
                {
                    if (IsLoaded && ModAnimation.AniControlEnabled == 0 && Travel > 0)
                    {
                        var delta = TickPosition - ThumbOffset.X;
                        var distance = Math.Clamp(Math.Abs(delta) / Travel, 0, 1);
                        var time = (1 - Math.Pow(1 - distance, 3)) * 300 + (changeByKey ? 100 : 0);
                        ModAnimation.AniStart(ModAnimation.AaDouble(
                            step => SetPosition(ThumbOffset.X + (double)step!), delta, Math.Max(1, (int)Math.Round(time)),
                            ease: time > 50 ? new ModAnimation.AniEaseOutFluent() : new ModAnimation.AniEaseLinear()),
                            "MySlider Progress " + Uuid);
                    }
                    else RefreshWidth(null, null);
                }

                if (ModAnimation.AniControlEnabled == 0)
                    Change?.Invoke(this, false);
            }

            catch (Exception ex)
            {
                ModBase.Log(
                    ex,
                    "滑动条进度改变出错",
                    ModBase.LogLevel.Hint,
                    userSummary: Lang.Text("Application.Control.Error.OperationFailed"));
            }
        }
    }

    // 按键改变

    public uint ValueByKey { get; set; } = 1U;
    public event ChangeEventHandler? Change;
    public event PreviewChangeEventHandler? PreviewChange;

    private double Travel => Math.Max(0, ActualWidth - Thumb.Width);
    private double TickPosition => MaxValue > 0 ? Travel * Math.Min(_Value, MaxValue) / MaxValue : 0;

    private void RefreshWidth(object? sender, SizeChangedEventArgs? e)
    {
        ModAnimation.AniStop("MySlider Progress " + Uuid);
        SetPosition(TickPosition);
    }

    private void SetPosition(double x)
    {
        // Only change render transforms. Width and Margin would relayout the settings page on each move.
        var travel = Travel;
        var track = Math.Max(1, ActualWidth - 2);
        ThumbOffset.X = Math.Clamp(x, 0, travel);
        ForeScale.ScaleX = ThumbOffset.X / track;
        BackScale.ScaleX = (travel - ThumbOffset.X) / track;
    }

    private void DragStart(object sender, MouseButtonEventArgs e)
    {
        if (Travel <= 0 || !CaptureMouse()) return;
        e.Handled = true;
        ModMain.dragControl = this;
        MouseMove += OnDragMouseMove;
        ModAnimation.AniStop("MySlider Progress " + Uuid);
        ModAnimation.AniStop("MySlider KeyPopup " + Uuid);
        RefreshColor();
        ModAnimation.AniStart(
            ModAnimation.AaScaleTransform(ThumbBody, 1.3d - ((ScaleTransform)ThumbBody.RenderTransform).ScaleX, 40,
                ease: new ModAnimation.AniEaseOutFluent()), "MySlider Scale " + Uuid);
        DragDoing();
    }

    public void DragDoing() => DragTo(Mouse.GetPosition(PanMain).X);

    private void OnDragMouseMove(object sender, MouseEventArgs e) => DragTo(e.GetPosition(PanMain).X);

    private void DragTo(double pointerX)
    {
        if (Travel <= 0) return;
        // Follow sub-tick movement without changing the saved setting until the next tick.
        SetPosition(pointerX - Thumb.Width / 2);
        var next = (int)Math.Round(ThumbOffset.X / Travel * MaxValue);
        var changed = next != Value;
        if (changed) Value = next;
        if (getHintText is not null && ReferenceEquals(ModMain.dragControl, this) && (changed || !Popup.IsOpen))
            RefreshPopup();
    }

    public void DragStop()
    {
        MouseMove -= OnDragMouseMove;
        if (ReferenceEquals(ModMain.dragControl, this)) ModMain.dragControl = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        SetPosition(TickPosition);
        RefreshColor();
        ModAnimation.AniStart(
            ModAnimation.AaScaleTransform(ThumbBody, 1d - ((ScaleTransform)ThumbBody.RenderTransform).ScaleX, 200,
                ease: new ModAnimation.AniEaseOutFluent()), "MySlider Scale " + Uuid);
        Popup.IsOpen = false;
    }

    public void RefreshPopup()
    {
        if (getHintText is null)
            return;
        Popup.HorizontalOffset = TickPosition;
        Popup.IsOpen = true;
        TextHint.Text = getHintText.DynamicInvoke(Value)?.ToString() ?? "";
        var typeface = new Typeface(TextHint.FontFamily, TextHint.FontStyle, TextHint.FontWeight, TextHint.FontStretch);
        var formattedText = new FormattedText(TextHint.Text, Thread.CurrentThread.CurrentCulture,
            TextHint.FlowDirection, typeface, TextHint.FontSize, TextHint.Foreground, ModBase.dpi);
        TextHint.Width = formattedText.Width; // 使用手动测量的宽度修复 #1057
    }

    // 指向动画

    private void RefreshColor()
    {
        try
        {
            // 判断当前颜色
            string foregroundName;
            string dotFillName;
            int animationTime;
            if (IsEnabled)
            {
                if (ModMain.dragControl is not null && ModMain.dragControl.Equals(this) || IsMouseOver)
                {
                    foregroundName = "ColorBrush3";
                    dotFillName = "ColorBrush3";
                    animationTime = 40;
                }
                else
                {
                    foregroundName = "ColorBrushBg0";
                    dotFillName = "ColorBrushBg0";
                    animationTime = 100;
                }
            }
            else
            {
                foregroundName = "ColorBrushGray5";
                dotFillName = "ColorBrushGray5";
                animationTime = 200;
            }

            // 触发颜色动画
            if (IsLoaded && ModAnimation.AniControlEnabled == 0) // 防止默认属性变更触发动画
            {
                // 有动画
                ModAnimation.AniStart(
                    new[]
                    {
                        ModAnimation.AaColor(this, BorderBrushProperty, foregroundName, animationTime),
                        ModAnimation.AaColor(ShapeDot, Shape.FillProperty, dotFillName, animationTime)
                    }, "MySlider Color " + Uuid);
            }
            else
            {
                // 无动画
                ModAnimation.AniStop("MySlider Color " + Uuid);
                SetResourceReference(BorderBrushProperty, foregroundName);
                ShapeDot.SetResourceReference(Shape.FillProperty, dotFillName);
            }
        }

        catch (Exception ex)
        {
            ModBase.Log(ex, "滑动条颜色改变出错");
        }
    }

    private void MySlider_MouseEnter()
    {
        Focus(); // 确保按键能改变值
    }

    private void MySlider_KeyDown(object sender, KeyEventArgs e)
    {
        // 拒绝一边拖动一边用按键改变
        if (ReferenceEquals(this, ModMain.dragControl))
            return;
        // 改变值
        if (e.Key == Key.Left)
        {
            changeByKey = true;
            Value = (int)(Value - ValueByKey);
            changeByKey = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            changeByKey = true;
            Value = (int)(Value + ValueByKey);
            changeByKey = false;
            e.Handled = true;
        }
        else
        {
            return;
        }

        // 更新 Popup
        if (getHintText is not null)
        {
            RefreshPopup();
            ModAnimation.AniStop("MySlider KeyPopup " + Uuid);
            ModAnimation.AniStart(
                ModAnimation.AaCode(() => Popup.IsOpen = false, (int)Math.Round(700d * ModAnimation.aniSpeed)),
                "MySlider KeyPopup " + Uuid);
        }
    }
}
