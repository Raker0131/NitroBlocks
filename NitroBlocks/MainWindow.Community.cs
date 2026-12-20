using System.Windows;
using NitroBlocks.Dialogs;
using NitroBlocks.Services;

namespace NitroBlocks;

// File › Share Online, Browse Online Games and Sign Out: the Studio's side of the NitroBlocks Community site.
// The windows are in Dialogs/CommunityWindows.cs, the talking to the site in Services/Community.cs.
public partial class MainWindow
{
    async void ShareOnline_Click(object sender, RoutedEventArgs e)
    {
        Tabs.SelectedItem = _gameTab;
        if (_gameTab.IsMod)
        {
            MessageBox.Show(this, "Mods can't be shared online yet: only block games.", "Share Online", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        GalleryIndex? gallery;
        try { gallery = await Community.Current.Gallery(); }
        catch (CommunityError ex) { MessageBox.Show(this, ex.Message, "Share Online", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (gallery != null)
        {
            // A GitHub gallery: make the files and open GitHub's upload page.
            var w = GalleryShareWindow.Run(this, _gameTab.Project, () => _gameTab.Build(), gallery, _settings);
            if (w?.PullRequest is { } pr)
            {
                if (MessageBox.Show(this, $"“{_gameTab.Project.Title}” is sent to the gallery.\n\nA robot checks it, and if it's all right, it shows up in the gallery a few minutes later. GitHub tells you by email.\n\nOpen its page on GitHub (where you can follow along)?",
                        "Shared", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    CommunityLook.OpenInBrowser(pr);
            }
            else if (w != null)
                MessageBox.Show(this, $"Your game's files are in:\n{w.Folder}\n\nGitHub's upload page is open in your web browser:\n1. Drag the three files onto it.\n2. Press \"Propose changes\", then \"Create pull request\".\n\nA robot checks your game, and if it's all right, it shows up in the gallery a few minutes later.",
                    "Almost shared", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!await CommunitySignIn.Ensure(this, Community.Current, _settings)) return;
        long? id = ShareWindow.Run(this, Community.Current, _gameTab.Project, () => _gameTab.Build());
        if (id == null) return;
        // Remember where it went, so the next Share Online offers to update it.
        if (_gameTab.Project.OnlineId != id) { _gameTab.Project.OnlineId = id; _gameTab.MarkChanged(); }
        if (MessageBox.Show(this, $"“{_gameTab.Project.Title}” is on NitroBlocks Community now.\n\nOpen its page in your web browser?", "Shared",
                MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            CommunityLook.OpenInBrowser(Community.Current.PageOf(id.Value));
    }

    void BrowseOnline_Click(object sender, RoutedEventArgs e)
    {
        if (BrowseWindow.Run(this, Community.Current) is { } p) OpenProject(p.Respace(), null);
    }

    async void CommunitySignOut_Click(object sender, RoutedEventArgs e)
    {
        if (GitHubShare.Current.SignedIn) GitHubShare.Current.SignOut();
        if (Community.Current.SignedIn) await Community.Current.SignOut();
    }
}
