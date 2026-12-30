using System.Runtime.InteropServices;

namespace CalioPdf.App.Windows;

/// <summary>Un documento en la cola de una impresora de Windows.</summary>
/// <param name="Key">El número se repite al reiniciar la cola de Windows: con la hora de envío, no.</param>
internal sealed record PrintJob(int Id, string Key, uint Status, string Owner, string Document)
{
    /// <summary>Parado por un error: no va a seguir solo.</summary>
    public bool Stuck => (Status & (0x2 | 0x20 | 0x40 | 0x200 | 0x400)) != 0;
    /// <summary>Ya se imprimió, y la cola lo conserva.</summary>
    public bool Done => !Stuck && (Status & (0x4 | 0x8 | 0x10 | 0x800)) == 0 && (Status & (0x80 | 0x1000 | 0x2000)) != 0;
    /// <summary>Se está imprimiendo o espera su turno. Uno en pausa no cuenta: lo ha parado alguien.</summary>
    public bool Busy => !Stuck && !Done && (Status & 0x1) == 0;
}

/// <summary>La cola de una impresora: lo que hay, volver a imprimir y quitar. Son las funciones de winspool.h.</summary>
internal static class PrintQueue
{
    [StructLayout(LayoutKind.Sequential)]
    private struct JobInfo
    {
        public uint Id;
        public IntPtr Printer, Machine, User, Document, DataType, StatusText;
        public uint Status, Priority, Position, TotalPages, PagesPrinted;
        // Un SYSTEMTIME: 16 octetos seguidos, sin alinear a 8.
        public uint Sent1, Sent2, Sent3, Sent4;
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode)] private static extern bool OpenPrinter(string name, out IntPtr printer, IntPtr defaults);
    [DllImport("winspool.drv")] private static extern bool ClosePrinter(IntPtr printer);
    [DllImport("winspool.drv", EntryPoint = "EnumJobsW")] private static extern bool EnumJobs(IntPtr printer, uint first, uint count, uint level, IntPtr buffer, uint size, out uint needed, out uint returned);
    [DllImport("winspool.drv", EntryPoint = "SetJobW")] private static extern bool SetJob(IntPtr printer, uint job, uint level, IntPtr data, uint command);

    /// <summary>Lo que hay en la cola, por orden de llegada. Nada si la cola no contesta.</summary>
    public static List<PrintJob>? Jobs(string printer)
    {
        if (!OpenPrinter(printer, out IntPtr handle, 0)) return null;
        IntPtr buffer = 0;
        try
        {
            EnumJobs(handle, 0, 999, 1, 0, 0, out uint needed, out _);
            // Entre preguntar cuánto ocupa y leerlo puede llegar otro.
            for (int turn = 0; turn < 4; turn++)
            {
                if (needed == 0) return [];
                uint size = needed + 4096;
                buffer = Marshal.ReAllocHGlobal(buffer, (nint)size);
                if (!EnumJobs(handle, 0, 999, 1, buffer, size, out needed, out uint count)) continue;
                var jobs = new List<PrintJob>();
                for (int i = 0; i < count; i++)
                {
                    JobInfo job = Marshal.PtrToStructure<JobInfo>(buffer + i * Marshal.SizeOf<JobInfo>());
                    jobs.Add(new((int)job.Id, $"{job.Id} {job.Sent1:X} {job.Sent2:X} {job.Sent3:X} {job.Sent4:X}", job.Status, Marshal.PtrToStringUni(job.User) ?? "", Marshal.PtrToStringUni(job.Document) ?? ""));
                }
                return jobs;
            }
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            ClosePrinter(handle);
        }
    }

    public static bool Restart(string printer, int job) => Order(printer, job, 4);
    public static bool Remove(string printer, int job) => Order(printer, job, 5);

    private static bool Order(string printer, int job, uint command)
    {
        if (!OpenPrinter(printer, out IntPtr handle, 0)) return false;
        try { return SetJob(handle, (uint)job, 0, 0, command); }
        finally { ClosePrinter(handle); }
    }
}
