// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

/// <summary>
/// The account is its own surface under the rail (<see cref="AccountRegionIndex"/> in the window shapes), as wide as
/// the rail and separated from it by the same gap as the body. Collapsed it is a small frosted square with the avatar;
/// as the rail expands it opens into a card with the avatar at the top left and the name and sign-in below it. A custom
/// picture covers the whole open card (shaded towards the words, which turn white); without one the card stays glass.
/// The picture is bound to the account in use (<see cref="global::PCL.AccountCardPictures"/>), like its card in the
/// account switcher.
/// </summary>
public partial class GlassLauncherView
{
    /// <summary>Index of the account card in <see cref="GetSurfaceRegions"/>, after rail, body and window buttons.</summary>
    public const int AccountRegionIndex = 3;
    public const double AccountCardCollapsedHeight = 64;
    private const double AccountCardExpandedHeight = 116, AccountCardGap = 12, AccountCardInnerRadius = 11;
    private double _accountCardProgress = -1;
    private bool _accountCardHasPicture;
    private string? _accountCardKey;
    private string _accountCardName = string.Empty;

    private void InitializeAccountCard()
    {
        AccountCardContent.Clip = new RectangleGeometry { RadiusX = AccountCardInnerRadius, RadiusY = AccountCardInnerRadius };
        RailPresentation.Margin = new Thickness(0, 0, 0, AccountCardCollapsedHeight + AccountCardGap);
    }

    private void AccountCardPictureChanged(string key)
    {
        if (!_disposed && key == _accountCardKey) _ = LoadAccountCardPictureAsync(key);
    }

    /// <summary>Called with the account shown on the rail: when it changes, the card shows that account's picture.</summary>
    private void RefreshAccountCardPicture(string name, string? key, string? uuid)
    {
        _accountCardName = name;
        AccountUuidText.Text = global::PCL.AccountCardPictures.ShortUuid(uuid) ?? string.Empty;
        _accountCardProgress = -1; // re-evaluate the UUID's visibility
        ApplyAccountCard(_railExpandMotion?.Value ?? 0);
        if (key == _accountCardKey) return;
        _accountCardKey = key;
        if (key is null) { SetAccountCardPicture(null); return; }
        if (global::PCL.AccountCardPictures.TryGetCached(key, out var cached)) SetAccountCardPicture(cached);
        else _ = LoadAccountCardPictureAsync(key);
    }

    private async Task LoadAccountCardPictureAsync(string key)
    {
        ImageSource? picture = await global::PCL.AccountCardPictures.LoadAsync(key, adoptLegacy: true);
        if (!_disposed && key == _accountCardKey) SetAccountCardPicture(picture);
    }

    private void SetAccountCardPicture(ImageSource? picture)
    {
        _accountCardHasPicture = picture is not null;
        AccountCardImage.Source = picture;
        ApplyHomeIdentityPicture(picture);
        ApplyAccountCardTone();
        _accountCardProgress = -1; // repaint the backdrop for the current state
        ApplyAccountCard(_railExpandMotion?.Value ?? 0);
    }

    /// <summary>White words with a soft shadow over a picture; the theme's text colours over plain glass.</summary>
    private void ApplyAccountCardTone()
    {
        bool picture = _accountCardHasPicture;
        if (picture) AccountNameText.Foreground = Brushes.White;
        else AccountNameText.ClearValue(TextBlock.ForegroundProperty);
        AccountNameText.Effect = picture ? new DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = .55, Color = Colors.Black, RenderingBias = RenderingBias.Performance } : null;
        if (picture) AccountUuidText.Foreground = new SolidColorBrush(Color.FromArgb(0xB3, 255, 255, 255));
        else AccountUuidText.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        foreach (var run in AccountNameText.Inlines.OfType<Run>().Skip(1))
        {
            if (picture) run.Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 255, 255, 255));
            else run.SetResourceReference(TextElement.ForegroundProperty, "GlassSecondaryTextBrush");
        }
    }

    private static double EaseOutCubicClamped(double value) => 1 - Math.Pow(1 - Math.Clamp(value, 0, 1), 3);

    /// <summary>Follows the rail: the card keeps the rail's visible width and opens into the profile card as it expands.</summary>
    private void ApplyAccountCard(double value)
    {
        double width = Math.Max(AccountCardCollapsedHeight, _railVisibleWidth);
        if (AccountCardSurface.Width != width) AccountCardSurface.Width = width;
        // Expanding, the card opens once the rail has mostly widened; collapsing, it closes in the first part of the travel.
        double e = _railExpanded ? EaseOutCubicClamped((value - .15) / .75) : EaseOutCubicClamped((value - .3) / .7);
        if (Math.Abs(e - _accountCardProgress) < .0005) return;
        _accountCardProgress = e;
        double height = AccountCardCollapsedHeight + (AccountCardExpandedHeight - AccountCardCollapsedHeight) * e;
        AccountCardSurface.Height = height;
        RailPresentation.Margin = new Thickness(0, 0, 0, height + AccountCardGap);
        AccountButton.Margin = new Thickness(10 - 4 * e);
        // The picture only shows on the open card; folded, the square is plain frosted glass.
        double backdrop = _accountCardHasPicture ? e : 0;
        AccountCardBackdrop.Opacity = backdrop;
        AccountCardBackdrop.Visibility = backdrop > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Collapsed;
        // Folded, the avatar is centred in the square; open, it sits at the top left above the name.
        double size = 32 + 14 * e, inset = 5 + 3 * e;
        AccountAvatarHost.Width = AccountAvatarHost.Height = size;
        AccountAvatarHost.Margin = new Thickness(inset, inset, 0, 0);
        AccountAvatarClip.Rect = new Rect(0, 0, size, size);
        AccountAvatarClip.RadiusX = AccountAvatarClip.RadiusY = 5 + 3 * e;
        AccountNameText.Margin = new Thickness(inset, inset + size + 8, 20, 0);
        // The UUID only fits the open card; it fades in with the words.
        bool uuid = AccountUuidText.Text.Length > 0 && e > MotionTokens.VisibilityThreshold;
        AccountUuidText.Visibility = uuid ? Visibility.Visible : Visibility.Collapsed;
        AccountUuidText.Opacity = EaseOutCubicClamped((e - .5) / .5);
    }

    private void AccountCardContent_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (AccountCardContent.Clip is RectangleGeometry clip) clip.Rect = new Rect(e.NewSize);
    }

    private void AccountButton_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_accountCardProgress < .5) return;
        e.Handled = true;
        ChooseAccountCardPicture();
    }

    private void ChooseAccountCardPicture()
    {
        if (_accountCardKey is not { } key) { global::PCL.ModMain.Hint("登录账号后才能为它设置卡片背景。"); return; }
        _ = global::PCL.AccountCardPictures.ChooseAsync(key, _accountCardName);
    }

    // ---------- Shuffle ----------

    private Grid? _accountCardStack;
    private SpringMotion? _accountShuffle;
    private Image? _accountShuffleGhost;
    private Transform? _accountShuffleTransform;
    private bool _accountShuffling;

    /// <summary>
    /// Called just before the rail shows another account, character or sign-in. The whole card is cut from the deck:
    /// still showing the old account, it lifts off, tips and fades; then the next card comes up from behind with the
    /// new account. The window shape and its frosted backdrop follow the moving card every frame.
    /// </summary>
    private void BeginAccountCardShuffle()
    {
        // Not while the startup splash is pending or running: the splash moves and fades the card itself (the account
        // is often filled in during startup, which is no switch the player made).
        if (!IsLoaded || !AccountCardSurface.IsVisible || _splashRequested || _splashActive || _farewellActive || _depthActive ||
            !MotionPreferences.AllowsAnimation || _state.ReduceMotion) return;
        Size size = AccountCardContent.RenderSize;
        if (size.Width < 1 || size.Height < 1) return;
        // A shuffle still running finishes at once (its spring is disposed only after it ends).
        if (_accountShuffling) _accountShuffle?.Snap(1);

        // The old account stays on the card, as a picture, until the card has left.
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        var snapshot = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi.DpiScaleX), (int)Math.Ceiling(size.Height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        snapshot.Render(AccountCardContent);
        snapshot.Freeze();
        if (_accountCardStack is null)
        {
            AccountSurface.Child = null;
            _accountCardStack = new Grid { Children = { AccountCardContent } };
            AccountSurface.Child = _accountCardStack;
        }
        var ghost = new Image { Source = snapshot, Width = size.Width, Height = size.Height, Stretch = Stretch.Fill, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _accountCardStack.Children.Add(ghost);
        _accountShuffleGhost = ghost;

        // Scale and shift only: the window shape is an upright rounded rectangle around the card, so a tilted card
        // would leave its corners showing.
        var scale = new ScaleTransform();
        var shift = new TranslateTransform();
        AccountCardSurface.RenderTransformOrigin = new Point(.5, .5);
        AccountCardSurface.RenderTransform = _accountShuffleTransform = new TransformGroup { Children = { scale, shift } };
        double height = AccountCardSurface.ActualHeight;
        _accountShuffling = true;
        SpringMotion? motion = null;
        // Owned by the view (always loaded here); critically damped so the progress never runs back.
        motion = new SpringMotion(this, 0, value =>
        {
            double p = Math.Clamp(value, 0, 1);
            if (p < .45)
            {
                // The card with the old account lifts off the deck, shrinking away, and fades.
                double q = p / .45, eased = q * q * (3 - 2 * q);
                shift.Y = -height * .3 * eased;
                scale.ScaleX = scale.ScaleY = 1 - .12 * eased;
                AccountCardSurface.Opacity = 1 - eased;
            }
            else
            {
                // The next card, with the new account, comes up from behind.
                if (_accountShuffleGhost is { } old) { _accountCardStack?.Children.Remove(old); _accountShuffleGhost = null; }
                double q = (p - .45) / .55, eased = 1 - Math.Pow(1 - q, 3);
                shift.Y = 14 * (1 - eased);
                scale.ScaleX = scale.ScaleY = .88 + .12 * eased;
                AccountCardSurface.Opacity = eased;
            }
            SyncSurfaceRegions();
            if (value >= .999 && motion is { IsRunning: false })
            {
                EndAccountCardShuffle();
                SpringMotion finished = motion;
                Dispatcher.BeginInvoke(new Action(finished.Dispose));
            }
        }, new SpringParameters(.62, 1)) { MaxFrameSeconds = 1 / 30d };
        _accountShuffle = motion;
        motion.Retarget(1);
    }

    private void EndAccountCardShuffle()
    {
        if (!_accountShuffling) return;
        _accountShuffling = false;
        if (_accountShuffleGhost is { } ghost) { _accountCardStack?.Children.Remove(ghost); _accountShuffleGhost = null; }
        // Only undo what the shuffle set: another motion (splash, shell switch) may own the card by now.
        if (ReferenceEquals(AccountCardSurface.RenderTransform, _accountShuffleTransform))
        {
            AccountCardSurface.RenderTransform = Transform.Identity;
            AccountCardSurface.Opacity = 1;
        }
        _accountShuffleTransform = null;
        SyncSurfaceRegions();
    }

    /// <summary>Ends a running shuffle at once, before another motion takes the card over.</summary>
    private void CancelAccountCardShuffle()
    {
        if (!_accountShuffling) return;
        SpringMotion? motion = _accountShuffle;
        _accountShuffle = null;
        motion?.Dispose();
        EndAccountCardShuffle();
    }
}
