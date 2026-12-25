using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HWBench.Core;

/// <summary>
/// Guarda cada registro em um arquivo .json.gz com duas linhas: os metadados e as amostras.
/// Assim a lista de registros lê só a primeira linha de cada arquivo.
/// </summary>
public sealed partial class SessionStore(string folder)
{
    private const string Extension = ".json.gz";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Lock _gate = new();

    public string Folder => folder;

    public static string NewId(DateTimeOffset now) => $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

    public string PathOf(string id) => ValidId().IsMatch(id)
        ? Path.Combine(folder, id + Extension)
        : throw new ArgumentException("Identificador de registro inválido.", nameof(id));

    public void Save(Session session)
    {
        var path = PathOf(session.Meta.Id);
        lock (_gate)
        {
            Directory.CreateDirectory(folder);
            var temp = path + ".tmp";
            using (var file = File.Create(temp))
            {
                using (var gzip = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true))
                {
                    JsonSerializer.Serialize(gzip, session.Meta, Json);
                    gzip.WriteByte((byte)'\n');
                    JsonSerializer.Serialize(gzip, session.Data, Json);
                }
                // Um PC em teste de estresse pode travar: os dados precisam estar no disco antes de trocar o arquivo.
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
    }

    public Session Load(string id)
    {
        lock (_gate)
        {
            using var reader = Open(PathOf(id));
            var meta = JsonSerializer.Deserialize<SessionMeta>(reader.ReadLine() ?? "", Json);
            var data = JsonSerializer.Deserialize<SessionData>(reader.ReadToEnd(), Json);
            if (meta is null || data is null) throw new InvalidDataException("O arquivo do registro está incompleto.");
            return new Session(meta, data);
        }
    }

    /// <summary>Registros do mais novo para o mais antigo; arquivos ilegíveis vão para <paramref name="unreadable"/>.</summary>
    public IReadOnlyList<SessionMeta> List(out IReadOnlyList<string> unreadable)
    {
        var result = new List<SessionMeta>();
        var bad = new List<string>();
        unreadable = bad;
        if (!Directory.Exists(folder)) return result;
        lock (_gate)
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*" + Extension))
            {
                try
                {
                    using var reader = Open(path);
                    var meta = JsonSerializer.Deserialize<SessionMeta>(reader.ReadLine() ?? "", Json);
                    // O nome do arquivo manda: uma cópia manual teria o mesmo Id do original.
                    var id = Path.GetFileName(path)[..^Extension.Length];
                    if (meta is null || !ValidId().IsMatch(id)) bad.Add(Path.GetFileName(path));
                    else result.Add(meta with { Id = id });
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
                {
                    bad.Add(Path.GetFileName(path));
                }
            }
        }
        return result.OrderByDescending(m => m.StartedAt).ToList();
    }

    public SessionMeta Update(string id, string name, string note, double? ambient)
    {
        lock (_gate)
        {
            var session = Load(id);
            var meta = session.Meta with { Id = id, Name = name, Note = note, Ambient = ambient };
            Save(session with { Meta = meta });
            return meta;
        }
    }

    private static StreamReader Open(string path) =>
        new(new GZipStream(File.OpenRead(path), CompressionMode.Decompress), Encoding.UTF8);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ()_\-]{0,99}$")]
    private static partial Regex ValidId();
}
