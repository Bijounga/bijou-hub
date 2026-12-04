using Android.Content;
using Android.Views;
using Android.Widget;

namespace BijouHub.Droid;

// A row that slides sideways: far enough left or right and it does that thing, with the name of it
// showing underneath. Up-and-down movement is left alone, so the page still scrolls.
public class SwipeRow : FrameLayout
{
    private readonly View _content;
    private readonly TextView _hint;
    private readonly string _rightText;
    private readonly Action<bool> _held;
    private readonly Action _left;
    private readonly Action _right;
    private readonly int _slop;

    private float _startX, _startY;
    private bool _swiping;

    public SwipeRow(Context context, View content, string rightText, Action<bool> held, Action left, Action right) : base(context)
    {
        (_content, _rightText, _held, _left, _right) = (content, rightText, held, left, right);
        _slop = ViewConfiguration.Get(context)!.ScaledTouchSlop;

        _hint = Ui.Text(context, "", 14, Look.Now.OnAccent, bold: true);
        _hint.CompoundDrawablePadding = Ui.Dp(context, 8);
        _hint.SetPadding(Ui.Dp(context, 16), 0, Ui.Dp(context, 16), 0);
        _hint.Visibility = ViewStates.Invisible;
        AddView(_hint, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        content.SetBackgroundColor(Look.Now.Panel); // covers the hint until slid aside
        AddView(content, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
    }

    // Takes the touch from the checkbox once it's clearly a sideways slide.
    public override bool OnInterceptTouchEvent(MotionEvent? e)
    {
        if (e!.Action == MotionEventActions.Down) Begin(e);
        else if (e.Action == MotionEventActions.Move) Sideways(e);
        return _swiping;
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        switch (e!.Action)
        {
            case MotionEventActions.Down:
                Begin(e);
                break;
            case MotionEventActions.Move:
                if (!_swiping) Sideways(e);
                if (_swiping) Slide(e.RawX - _startX);
                break;
            case MotionEventActions.Up:
                var moved = e.RawX - _startX;
                var act = _swiping && Math.Abs(moved) > Width * 0.35f ? (moved < 0 ? _left : _right) : null;
                End();
                // After this touch is over: it rebuilds the screen this row is on.
                if (act != null) Post(act);
                break;
            case MotionEventActions.Cancel:
                End();
                break;
        }
        return true;
    }

    private void Begin(MotionEvent e) => (_startX, _startY, _swiping) = (e.RawX, e.RawY, false);

    private void Sideways(MotionEvent e)
    {
        float dx = Math.Abs(e.RawX - _startX), dy = Math.Abs(e.RawY - _startY);
        if (dx <= _slop || dx <= dy * 1.5f) return;
        _swiping = true;
        _held(true);
        Parent!.RequestDisallowInterceptTouchEvent(true); // the page mustn't scroll now
    }

    private void Slide(float by)
    {
        _content.TranslationX = by;
        var deleting = by < 0;
        _hint.Visibility = ViewStates.Visible;
        _hint.SetBackgroundColor(deleting ? Look.Now.Danger : Look.Now.Hazard);
        _hint.SetCompoundDrawables(deleting ? null : Ui.Icon(Context!, Resource.Drawable.ic_star, Look.Now.OnAccent, 16), null, null, null);
        _hint.Gravity = (deleting ? GravityFlags.End : GravityFlags.Start) | GravityFlags.CenterVertical;
        _hint.Text = deleting ? "Delete" : _rightText;
        // Faint until it's far enough to count.
        _hint.Alpha = Math.Abs(by) > Width * 0.35f ? 1f : 0.45f;
    }

    private void End()
    {
        if (_swiping) _held(false);
        _swiping = false;
        _content.TranslationX = 0;
        _hint.Visibility = ViewStates.Invisible;
    }
}
