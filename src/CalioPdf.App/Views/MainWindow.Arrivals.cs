using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Documents;

namespace CalioPdf.App.Views;

/// <summary>Lo que se abre sin que lo pida esta ventana (el Explorador, otra copia del programa, la impresora) espera a que se acabe lo que hay entre manos.
/// Si no, cambiaría el documento de delante debajo de un diálogo, y lo que se aceptara en él iría a parar a otro.</summary>
public sealed partial class MainWindow
{
    private int _choosing;
    private Pickers? _pickers;

    /// <summary>Los diálogos de Windows para elegir ficheros. Mientras hay uno abierto, la ventana está ocupada.</summary>
    private new Pickers StorageProvider => _pickers ??= new Pickers(base.StorageProvider, step => _choosing += step);

    private sealed class Pickers(IStorageProvider files, Action<int> count)
    {
        /// <summary>Solo en las pruebas: lo que «elige» la siguiente ventana de abrir, y la carpeta en la que se habría abierto.</summary>
        public static string? Next { get; set; }
        public static string? Asked { get; private set; }

        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options)
        {
            Asked = options.SuggestedStartLocation?.TryGetLocalPath() ?? "";
            if (Next is not { } file) return While(() => files.OpenFilePickerAsync(options));
            Next = null;
            return While(async () => (IReadOnlyList<IStorageFile>)(await files.TryGetFileFromPathAsync(file) is { } found ? [found] : []));
        }

        public Task<IStorageFolder?> TryGetFolderFromPathAsync(string path) => files.TryGetFolderFromPathAsync(path);
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options)
        {
            if (Next is not { } file) return While(() => files.SaveFilePickerAsync(options));
            Next = null;
            // El fichero tiene que estar para poder nombrarlo.
            if (!File.Exists(file)) File.WriteAllBytes(file, []);
            return While(() => files.TryGetFileFromPathAsync(file));
        }

        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options)
        {
            if (Next is not { } folder) return While(() => files.OpenFolderPickerAsync(options));
            Next = null;
            Directory.CreateDirectory(folder);
            return While(async () => (IReadOnlyList<IStorageFolder>)(await files.TryGetFolderFromPathAsync(folder) is { } found ? [found] : []));
        }
        public Task<IStorageFile?> TryGetFileFromPathAsync(string path) => files.TryGetFileFromPathAsync(path);

        private async Task<T> While<T>(Func<Task<T>> choose)
        {
            count(1);
            try { return await choose(); }
            finally { count(-1); }
        }
    }

    /// <summary>Hay un diálogo abierto o un cambio a medias.</summary>
    private bool Busy => _choosing > 0 || _applying || _editGate.CurrentCount == 0 || Dialogs.Current is { } open && open.Window != _folderSearch || OwnedWindows.Any(w => w is not GuideWindow && w != _folderSearch && w.IsVisible)
        || _folderSearch?.OwnedWindows.Any(w => w.IsVisible) == true;

    private readonly SemaphoreSlim _opening = new(1, 1);

    /// <summary>Abre ficheros que llegan de fuera, por orden y cuando no se está en medio de nada. True: el último es el que está delante.</summary>
    private async Task<bool> OpenArrivedAsync(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return false;
        await _opening.WaitAsync();
        try
        {
            if (Busy) SetStatus(files.Count == 1 ? T($"«{Path.GetFileName(files[0])}» se abrirá al terminar esto.") : T($"{files.Count} ficheros se abrirán al terminar esto."));
            while (Busy) await Task.Delay(200);
            bool front = false;
            foreach (string file in files) front = await OpenFileAsync(file);
            return front;
        }
        finally { _opening.Release(); }
    }

    /// <summary>Abre un fichero sin perder lo que se esté escribiendo. True: es el documento que ha quedado delante (con contraseña, dañado o si hay que convertirlo, no).</summary>
    private async Task<bool> OpenFileAsync(string path)
    {
        await SettledAsync();
        if (!await CommitAllAsync()) return false;
        if (!_testing && _tabs.FirstOrDefault(t => IsAt(t.Session, path)) is { } open) await SwitchTabAsync(open);
        else LoadFile(path);
        return _session is { } now && IsAt(now, path);
    }

    private static bool IsAt(DocumentSession session, string path) => SafeFile.Same(session.FilePath, path);
}
