using Windows.ApplicationModel.DataTransfer;

namespace WindowSill.App.Services;

/// <summary>
/// This PC's clipboard. Written when the Mac copies (Share Clipboard on); read only when the person
/// clicks Paste or pastes a pairing link, never by itself.
/// </summary>
public static class ClipboardService
{
    public static async Task<string?> ReadTextAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            return content.Contains(StandardDataFormats.Text) ? await content.GetTextAsync() : null;
        }
        catch (Exception) { return null; }   // another app holds the clipboard
    }

    public static void WriteText(string text)
    {
        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception) { }
    }
}
