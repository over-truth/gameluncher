using GameLauncher;
using GameLauncher.ViewModels;
using GameLauncher.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace GameLauncher.Controls;

public sealed partial class CoverCard : UserControl
{
    public CoverCard()
    {
        InitializeComponent();
        HandCursor.Apply(this);
    }

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (DataContext is not GameItemViewModel vm)
            return;
        if (FindPage() is not LibraryPage page)
            return;
        page.ShowGameMenu(vm, this);
        args.Handled = true;
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (DataContext is not GameItemViewModel vm || !vm.CanPlay)
            return;
        vm.PlayCommand?.Execute(null);
        e.Handled = true;
    }

    private LibraryPage? FindPage()
    {
        DependencyObject? current = this;
        while (current is not null)
        {
            if (current is LibraryPage page)
                return page;
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void OnEntered(object sender, PointerRoutedEventArgs e)
    {
        var motion = GameLauncher.Theming.ThemeService.Current?.ActiveSkin.Motion ?? 1.0;
        Animate(1.0 + 0.045 * motion, -8 * motion);
    }

    private void OnExited(object sender, PointerRoutedEventArgs e) => Animate(1, 0);

    private void Animate(double scale, double y)
    {
        var duration = new Duration(TimeSpan.FromMilliseconds(170));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var board = new Storyboard();
        board.Children.Add(Move(nameof(CompositeTransform.ScaleX), scale, duration, ease));
        board.Children.Add(Move(nameof(CompositeTransform.ScaleY), scale, duration, ease));
        board.Children.Add(Move(nameof(CompositeTransform.TranslateY), y, duration, ease));
        board.Begin();
    }

    private DoubleAnimation Move(string property, double to, Duration duration, EasingFunctionBase ease)
    {
        var animation = new DoubleAnimation { To = to, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(animation, Lift);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }
}
