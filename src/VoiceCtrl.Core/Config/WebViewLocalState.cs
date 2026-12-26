using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Config;

/// <summary>
/// Keeps the WebView2 engine under VoiceCtrl's windows from signing in to Microsoft (4.1 · 59).
/// At every start after its first, the engine's sign-in library (OneAuth) silently signs in with
/// the Windows Microsoft account and fetches that account's profile from substrate.office.com,
/// even though VoiceCtrl never turns on single sign-on. It does this only for profiles already in
/// the profile list of its <c>Local State</c> file. A profile missing from that list counts as
/// new and is left alone, and the engine writes the list back as it starts, so the list has to go
/// before every start.
/// </summary>
public static class WebViewLocalState
{
    /// <summary>Removes <c>profile.info_cache</c> from <c>EBWebView\Local State</c> under
    /// <paramref name="userDataFolder"/>, keeping everything else. Returns whether it removed
    /// anything. Never throws: a file it can't read or write is left as it is.</summary>
    public static bool ForgetProfileList(string userDataFolder)
    {
        string path = Path.Combine(userDataFolder, "EBWebView", "Local State");
        try
        {
            if (!File.Exists(path)
                || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root
                || root["profile"] is not JsonObject profile
                || !profile.Remove("info_cache"))
            {
                return false;
            }

            AtomicFile.WriteAllBytes(path, Encoding.UTF8.GetBytes(root.ToJsonString()));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SimpleFileLogger.LogError("WebView2: couldn't clear the profile list", ex);
            return false;
        }
    }
}
