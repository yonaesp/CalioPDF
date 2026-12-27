using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CalioPdf.App.Windows;

/// <summary>Un correo nuevo con el PDF ya adjunto, en el programa de correo del equipo. No se envía nada: se queda abierto para escribirlo.</summary>
internal static class Mail
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Message
    {
        public int Reserved; public string? Subject, Text, Kind, Received, Conversation;
        public int Flags; public IntPtr From; public int ToCount; public IntPtr To; public int FileCount; public IntPtr Files;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Attachment { public int Reserved, Flags, Position; public string Path, Name; public IntPtr Kind; }

    [DllImport("mapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int MAPISendMailW(IntPtr session, IntPtr window, ref Message message, int flags, int reserved);

    private const int LogonUi = 1, Dialog = 8, UserAbort = 1;

    /// <summary>True: se ha abierto el correo, o el usuario lo ha cancelado. False: este equipo no tiene un programa que admita adjuntos desde fuera.</summary>
    [SupportedOSPlatform("windows")]
    public static Task<bool> SendAsync(string path, string subject)
    {
        var done = new TaskCompletionSource<bool>();
        // El programa de correo se queda con el hilo hasta que se cierra el mensaje.
        var thread = new Thread(() =>
        {
            IntPtr files = IntPtr.Zero;
            try
            {
                if (!HasProgram()) { done.SetResult(false); return; }
                var file = new Attachment { Position = -1, Path = path, Name = Path.GetFileName(path) };
                files = Marshal.AllocHGlobal(Marshal.SizeOf<Attachment>());
                Marshal.StructureToPtr(file, files, false);
                var message = new Message { Subject = subject, Text = "", FileCount = 1, Files = files };
                int result = MAPISendMailW(IntPtr.Zero, IntPtr.Zero, ref message, LogonUi | Dialog, 0);
                done.SetResult(result is 0 or UserAbort);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or SEHException) { done.TrySetResult(false); }
            finally { if (files != IntPtr.Zero) { Marshal.DestroyStructure<Attachment>(files); Marshal.FreeHGlobal(files); } }
        }) { IsBackground = true, Name = "Correo" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>El correo de la web y el Outlook nuevo no se apuntan aquí, y sin esto Windows enseña un error en vez de fallar.</summary>
    [SupportedOSPlatform("windows")]
    private static bool HasProgram()
    {
        foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Clients\Mail");
            if (key?.GetValue("") is string { Length: > 0 } name && Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Clients\Mail\{name}") is { } own)
                using (own) if (own.GetValue("DLLPath") is string or null && own.GetValue("DLLPathEx") is not null || own.GetValue("DLLPath") is string || own.GetValue("MSIComponentID") is string) return true;
        }
        return false;
    }

    /// <summary>Lo que queda sin programa de correo: la carpeta con el PDF marcado, para arrastrarlo al mensaje.</summary>
    public static void ShowInFolder(string path) => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
}
