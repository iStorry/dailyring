using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Dailyring;

/// <summary>
/// Shows each game's real icon by reading it from the game you have installed (its Start menu
/// shortcut), so no game artwork is bundled with this app. Returns null if the game isn't found.
/// </summary>
static class GameIcons
{
    static readonly string[] StartMenus =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
    ];

    static readonly Dictionary<string, Task<ImageSource?>> Cache = [];

    /// <summary>Loads once per game; the cards and onboarding share the same image.</summary>
    public static Task<ImageSource?> LoadAsync(Game game) =>
        Cache.TryGetValue(game.Id, out var t) ? t : Cache[game.Id] = LoadUncachedAsync(game);

    static async Task<ImageSource?> LoadUncachedAsync(Game game)
    {
        try
        {
            string? iconFile = FindIconFile(game.ShortcutNames);
            if (iconFile is null) return null;

            var file = await StorageFile.GetFileFromPathAsync(iconFile);
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 96, ThumbnailOptions.ResizeThumbnail);
            if (thumb is null || thumb.Size == 0) return null;

            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumb);
            return bitmap;
        }
        catch (Exception ex)
        {
            Log.Write($"Couldn't load the {game.Name} icon: {ex.Message}");
            return null;
        }
    }

    /// <summary>The .ico (or .exe) a game's Start menu shortcut uses for its icon.</summary>
    static string? FindIconFile(string[] shortcutNames)
    {
        foreach (var root in StartMenus.Where(Directory.Exists))
        {
            var shortcut = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                .FirstOrDefault(f =>
                    (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    && shortcutNames.Contains(Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase));
            if (shortcut is null) continue;

            string? icon = shortcut.EndsWith(".url", StringComparison.OrdinalIgnoreCase)
                ? FromUrlShortcut(shortcut)
                : FromLnkShortcut(shortcut);
            if (icon is not null && File.Exists(icon)) return icon;
        }
        return null;
    }

    // Steam's .url shortcuts: "IconFile=C:\...\steam\games\<id>.ico"
    static string? FromUrlShortcut(string path) =>
        File.ReadLines(path)
            .Where(l => l.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
            .Select(l => l["IconFile=".Length..].Trim())
            .FirstOrDefault();

    // .lnk shortcuts: the icon location if set ("C:\...\hk4e_global.ico,0"), else the program itself.
    static string? FromLnkShortcut(string path)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return null;

        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic link = shell.CreateShortcut(path);
        string location = (string)link.IconLocation ?? "";
        string target = (string)link.TargetPath ?? "";

        int comma = location.LastIndexOf(',');
        string icon = comma >= 0 ? location[..comma] : location;
        return string.IsNullOrWhiteSpace(icon) ? target : Environment.ExpandEnvironmentVariables(icon);
    }
}
