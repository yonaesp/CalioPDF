using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Overlay;

namespace CalioPdf.App.Views;

/// <summary>La guía y su PDF de prácticas.</summary>
public sealed partial class MainWindow
{
    private GuideWindow? _guide;

    private void ShowGuide(int? chapter = null)
    {
        if (_guide is null)
        {
            var groups = Shortcuts.GroupBy(s => s.Group).Select(g => (g.Key, (IReadOnlyList<(string, string)>)[.. g.Select(s => (s.Keys, s.What))])).ToList();
            _guide = new GuideWindow(this, groups, c => _ = PracticeAsync(c));
            _guide.Closed += (_, _) => _guide = null;
            _guide.Show(this);
            _guide.Go(chapter ?? 0);
            return;
        }
        if (chapter is { } at) _guide.Go(at);
        _guide.Activate();
    }

    private void ShowKeys()
    {
        ShowGuide();
        _guide?.Go(_guide.KeysChapter);
    }

    /// <summary>Abre el PDF de prácticas (o vuelve a él, si sigue abierto), en su página y con la herramienta puesta.</summary>
    private async Task PracticeAsync(GuideChapter chapter)
    {
        // Lo que se esté escribiendo es del documento que hay delante, no del de prácticas.
        if (!await CommitAllAsync()) return;
        CloseEditor();
        CloseOverlayText();
        if (_session is not { Practice: true })
        {
            if (_tabs.FirstOrDefault(t => t.Session.Practice) is { } open) ShowTab(open);
            else
            {
                using var copy = new MemoryStream();
                using (Stream asset = GuideChapter.LocalAsset("practicas.pdf")) await asset.CopyToAsync(copy);
                OpenTab(DocumentSession.Unsaved(copy.ToArray(), T("Prácticas.pdf"), practice: true), keep: true);
            }
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        if (_session is null) return;
        SetTool(chapter.Mode switch { "editar" => Tool.EditText, "organizar" => Tool.Organize, _ => Tool.Select });
        // Al salir de «Organizar», la vista vuelve a donde estaba en cuanto se coloca: el salto va después.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        if (_session is null) return;
        if (chapter.Mode != "organizar") GoToPage(chapter.Page - 1);
        if (chapter.Mode == "marcas") await PlaceAsync(OverlayKind.Check);
        else if (chapter.Mode == "tachar") await RedactZonesAsync();
        else if (chapter.Mode == "firmar") await NewSignatureAsync();
        if (chapter.Mode is not ("marcas" or "tachar" or "firmar")) SetStatus(T("PDF de prácticas: cambia lo que quieras, es solo para probar."));
        Activate();
    }
}
