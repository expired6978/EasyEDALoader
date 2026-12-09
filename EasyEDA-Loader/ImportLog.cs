using System;
using System.Diagnostics;
using System.IO;

namespace EasyEDA_Loader {
  /// <summary>
  /// Minimal logging. Debug output goes to the debugger; warnings and import errors are also
  /// appended to the log file next to the libraries so failures can be diagnosed later.
  /// </summary>
  public static class Log {
    private static readonly object Lock = new object();

    public static void Debug(string message) => System.Diagnostics.Debug.WriteLine($"[EEL+] {message}");

    public static void Warn(string message) {
      Debug(message);
      Append($"WARNING {message}");
    }

    /// <summary>Records something worth knowing later in the log file (not shown to the user).</summary>
    public static void Info(string message) {
      Debug(message);
      Append($"INFO {message}");
    }

    private static void Append(string text) {
      try {
        // Settings may not be loaded yet when settings loading itself logs, so use a fixed path.
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            PluginInfo.DefaultFolderName);
        Directory.CreateDirectory(folder);
        lock (Lock) {
          File.AppendAllText(Path.Combine(folder, "import-errors.log"),
                             $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
        }
      } catch (IOException) {
        // Logging must never break an import.
      } catch (UnauthorizedAccessException) {
      }
    }

    internal static void AppendRaw(string text) => Append(text);
  }

  /// <summary>Collects per-primitive import errors so a partially failed import is visible.</summary>
  public static class ImportLog {
    private static int _errorCount;

    public static int ErrorCount => _errorCount;

    public static string LogPath => Settings.Current.LogPath;

    public static void Reset() => System.Threading.Interlocked.Exchange(ref _errorCount, 0);

    /// <summary>Logs a footprint primitive (silkscreen, outline, 3D model) that could not be imported.</summary>
    public static void Error(string context, Exception ex) {
      System.Threading.Interlocked.Increment(ref _errorCount);
      Write(context, ex);
    }

    /// <summary>Logs an error that is reported to the user some other way, without counting it.</summary>
    public static void Write(string context, Exception ex) {
      Log.Debug($"{context}: {ex.Message}");
      Log.AppendRaw($"{context}{Environment.NewLine}{ex}{Environment.NewLine}");
    }
  }
}
