using System.IO;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// ONNX Runtime settings for the speech model, passed to sherpa-onnx as a provider config file
/// ("cpu:&lt;file&gt;"). Its memory arena kept a long Dictation's working buffers for good: the
/// process held about 1.24 GB after one 26 s piece and 1.77 GB after a few, against 0.71 GB with
/// the arena off, for the same text at the same speed (4.1 · 85).
/// </summary>
internal static class OnnxSessionConfig
{
    private const string FileName = "onnx-session.cfg";

    /// <summary>Writes the file beside the model's own and returns the provider string that names
    /// it, or plain "cpu" when it can't be written: sherpa-onnx exits the process on a missing file.</summary>
    public static string WriteProvider(string modelDirectory)
    {
        try
        {
            string path = Path.Combine(modelDirectory, FileName);
            File.WriteAllText(path, "EnableCpuMemArena=0\n");
            return "cpu:" + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SimpleFileLogger.LogError("OnnxSessionConfig", ex);
            return "cpu";
        }
    }
}
