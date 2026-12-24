using System.IO;
using System.Text.Json;

namespace BCUKCompanion.Core.Actions;

/// <summary>
/// Shared load/save/backup-on-corruption logic for a companion app's action-config file(s) —
/// each just a JSON document containing whatever integration-specific state (devices, ...) the
/// app needs plus a list of <see cref="EventActionMapping"/>. Lives in Core so every companion
/// app gets this persistence logic for free instead of reimplementing it per app.
/// </summary>
public abstract class EventActionConfigStore<TConfig> where TConfig : new()
{
    private readonly JsonSerializerOptions serializerOptions;

    // Load() (background dispatch thread) and Save() (UI thread) can be called concurrently;
    // this keeps the read and the temp-file-write-then-move fully serialized within this
    // process so neither observes the other's half-finished file state.
    private readonly object syncRoot = new();

    /// <summary>Creates a store for <c>%APPDATA%\<paramref name="dataFolderName"/>\<paramref name="configFileName"/></c>.</summary>
    /// <param name="dataFolderName">The app's own data folder name (see <c>CompanionTrayAppOptions.DataFolderName</c>).</param>
    /// <param name="configFileName">The config file's name, relative to the data folder.</param>
    /// <param name="registry">The action kinds the file's mappings can contain.</param>
    /// <exception cref="ArgumentException"><paramref name="configFileName"/> is rooted or resolves outside the data folder.</exception>
    protected EventActionConfigStore(string dataFolderName, string configFileName, EventActionTypeRegistry registry)
    {
        var dataFolderPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), dataFolderName);
        ConfigFilePath = DataFolderPath.Resolve(dataFolderPath, configFileName, nameof(configFileName));
        serializerOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new EventActionJsonConverter(registry) },
        };
    }

    /// <summary>The full path of the config file.</summary>
    public string ConfigFilePath { get; }

    /// <summary>
    /// Makes a separate copy of <paramref name="action"/>, as saving and loading it would, so
    /// changing one never changes the other. An <see cref="UnrecognizedEventAction"/> is copied as it was read.
    /// </summary>
    /// <param name="action">The action to copy.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="InvalidOperationException">The action wouldn't load again, e.g. because its kind isn't registered.</exception>
    public IEventAction CopyAction(IEventAction action)
    {
        // Not through JSON, which would reformat the text it's saved back as.
        if (action is UnrecognizedEventAction unread)
        {
            return new UnrecognizedEventAction(unread.Kind, unread.RawJson, unread.Reason);
        }

        var json = JsonSerializer.Serialize(action, serializerOptions);
        // Not null: the converter handles JSON null itself and never returns null.
        var copy = JsonSerializer.Deserialize<IEventAction>(json, serializerOptions)!;
        return copy is UnrecognizedEventAction failed
            ? throw new InvalidOperationException(failed.Reason)
            : copy;
    }

    /// <summary>
    /// Reads the config file: <see cref="CreateWhenMissing"/> supplies the config when there's no
    /// file yet, a corrupt file is backed up to <c>.bak</c> and replaced by a new
    /// <typeparamref name="TConfig"/>, and every result passes through <see cref="OnLoaded"/>. A
    /// single action that can't be read (an unregistered kind, a bad value) doesn't make the file
    /// corrupt: it loads as an <see cref="UnrecognizedEventAction"/>, which is saved back unchanged.
    /// </summary>
    /// <returns>The loaded (or newly created) config, after <see cref="OnLoaded"/>.</returns>
    public TConfig Load()
    {
        lock (syncRoot)
        {
            return OnLoaded(File.Exists(ConfigFilePath) ? ReadConfigFile() : CreateWhenMissing());
        }
    }

    /// <summary>
    /// Supplies the config when the file doesn't exist yet: a new <typeparamref name="TConfig"/>
    /// by default. Override to seed a first run with defaults. Runs under the store's lock, which
    /// <see cref="Save"/> may re-enter from here; <see cref="OnLoaded"/> still runs on whatever
    /// this returns.
    /// </summary>
    /// <returns>The config to use in place of the missing file.</returns>
    protected virtual TConfig CreateWhenMissing() => new();

    /// <summary>
    /// Post-processes every loaded config before <see cref="Load"/> returns it — e.g. to drop
    /// entries a hand-edited file left invalid. Returns <paramref name="config"/> unchanged by default.
    /// </summary>
    /// <param name="config">The config just read from the file or supplied by <see cref="CreateWhenMissing"/>.</param>
    /// <returns>The config <see cref="Load"/> should return.</returns>
    protected virtual TConfig OnLoaded(TConfig config) => config;

    /// <summary>Reads and parses the existing file. A file that isn't valid JSON is backed up and replaced by a new <typeparamref name="TConfig"/>; I/O and permission errors propagate.</summary>
    /// <returns>The parsed config; a new <typeparamref name="TConfig"/> when the file is corrupt or holds JSON <c>null</c>.</returns>
    private TConfig ReadConfigFile()
    {
        try
        {
            var json = File.ReadAllText(ConfigFilePath);
            return JsonSerializer.Deserialize<TConfig>(json, serializerOptions) ?? new TConfig();
        }
        catch (JsonException)
        {
            // Only a genuine deserialization failure means the file is corrupt and safe to
            // reset. A transient sharing violation or permission error (IOException,
            // UnauthorizedAccessException) must propagate instead: treating those the same
            // as corruption would hand the caller an empty TConfig indistinguishable from a
            // real reset, and a subsequent Save() would then overwrite an otherwise-intact
            // file with that empty snapshot.
            AtomicFile.TryBackUp(ConfigFilePath);
            return new TConfig();
        }
    }

    /// <summary>Writes <paramref name="config"/> to the file with <see cref="AtomicFile"/>, so a crash or power cut mid-save can't leave it empty or half-written.</summary>
    /// <param name="config">The config to save.</param>
    public void Save(TConfig config)
    {
        lock (syncRoot)
        {
            AtomicFile.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(config, serializerOptions));
        }
    }
}
