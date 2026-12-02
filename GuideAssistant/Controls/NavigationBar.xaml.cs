using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GuideAssistant.Controls;

public sealed partial class NavigationBar : UserControl
{
    public event Action<string>? NavigateRequested;
    public event Action? BackRequested;
    public event Action? ForwardRequested;
    public event Action? RefreshRequested;
    public event Action? BookmarkRequested;
    public event Action? SettingsRequested;

    public NavigationBar() => InitializeComponent();

    public void SetUrl(string url) => UrlBox.Text = url;
    public void SetBookmarkState(bool isBookmarked)
        => BookmarkIcon.Symbol = isBookmarked ? Symbol.SolidStar : Symbol.OutlineStar;

    private void UrlBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        => NavigateRequested?.Invoke(args.QueryText);

    private void BackBtn_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();
    private void ForwardBtn_Click(object sender, RoutedEventArgs e) => ForwardRequested?.Invoke();
    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
    private void BookmarkBtn_Click(object sender, RoutedEventArgs e) => BookmarkRequested?.Invoke();
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
}
