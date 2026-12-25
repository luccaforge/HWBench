using System.IO;

namespace HWBench.App;

/// <summary>Registra as falhas em erros.log, ao lado dos registros, para dar para entender um problema depois.</summary>
public static class Log
{
    private const long MaxBytes = 256 * 1024;
    private static readonly Lock Gate = new();
    private static string? _path, _last;

    public static void Open(string path) => _path = path;

    public static void Write(string text)
    {
        lock (Gate)
        {
            if (_path is null || text == _last) return; // uma falha que se repete a cada leitura entra uma vez só
            _last = text;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes) File.Delete(_path);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Bridge.AppVersion.ToString(3)}] {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* não há mais onde avisar */ }
        }
    }
}
