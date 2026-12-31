using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace CalioPdf.Core;

/// <summary>Maneja otro programa o servicio de Windows por COM, llamando a sus funciones por el nombre: la voz, el escáner y Office.
/// Va directo a Windows y no por el COM que trae .NET: ese no existe en un programa compilado a código máquina, y estando apagado
/// (<c>BuiltInComInteropSupport</c>) dejó sin funcionar las tres cosas en la 1.1.0.
/// Lo que devuelve una llamada se suelta al soltar el objeto del que sale: se crea y se suelta en el mismo hilo.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class Automation : IDisposable
{
    private const int English = 0x409; // Excel falla si se le habla en un idioma que no tiene instalado; en inglés, nunca.
    private const ushort Method = 1, PropertyGet = 2, PropertyPut = 4, PropertyPutRef = 8;
    private const int PutName = -3, Failed = unchecked((int)0x80020009), NoArgument = unchecked((int)0x80020004);

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint how);
    [DllImport("ole32.dll", CharSet = CharSet.Unicode)] private static extern int CLSIDFromProgID(string name, out Guid id);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid id, IntPtr outer, uint where, in Guid what, out IntPtr made);

    [StructLayout(LayoutKind.Sequential)]
    private struct Arguments { public ComVariant* Values; public int* Names; public uint Count, Named; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Failure
    {
        public ushort Code, Reserved;
        public IntPtr Source, Description, Help;
        public uint HelpContext;
        public IntPtr Extra;
        public delegate* unmanaged[Stdcall]<Failure*, int> Fill;
        public int Result;
    }

    private static readonly Guid Dispatch = new("00020400-0000-0000-C000-000000000046");
    private readonly List<Automation> _made;
    private IntPtr _object;

    private Automation(IntPtr taken, List<Automation>? family)
    {
        _object = taken;
        _made = family ?? [];
        family?.Add(this);
    }

    /// <summary>¿Está instalado? «Word.Application», «SAPI.SpVoice»…</summary>
    public static bool Exists(string program) => CLSIDFromProgID(program, out _) >= 0;

    /// <summary>Null si no está instalado. Si está y no arranca, <see cref="COMException"/>.</summary>
    public static Automation? Create(string program)
    {
        // Si el hilo ya lo tiene puesto, no cambia nada.
        _ = CoInitializeEx(IntPtr.Zero, 0);
        if (CLSIDFromProgID(program, out Guid id) < 0) return null;
        const uint Here = 1, OtherProcess = 4;
        int result = CoCreateInstance(id, IntPtr.Zero, Here | OtherProcess, Dispatch, out IntPtr made);
        if (result < 0) throw new COMException(T($"{program} no arranca"), result);
        return new Automation(made, null);
    }

    /// <summary>Una propiedad o una función que solo devuelve algo: como en VBScript, sin tener que saber cuál de las dos es.</summary>
    public object? Get(string name, params object[] args) => Invoke(name, PropertyGet | Method, args);
    public Automation Child(string name, params object[] args) => Get(name, args) as Automation ?? throw new COMException(T($"{name} no devuelve un objeto"));
    public void Set(string name, object value) => Invoke(name, value is Automation ? PropertyPutRef : PropertyPut, [value]);
    public object? Call(string name, params object[] args) => Invoke(name, Method, args);

    private object? Invoke(string name, ushort how, object[] args)
    {
        ObjectDisposedException.ThrowIf(_object == IntPtr.Zero, this);
        void** table = *(void***)_object;
        Guid none = Guid.Empty;
        int id, result;
        fixed (char* letters = name)
        {
            char* one = letters;
            result = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, char**, uint, int, int*, int>)table[5])(_object, &none, &one, 1, English, &id);
        }
        if (result < 0) throw new COMException(T($"no tiene «{name}»"), result);
        var values = new ComVariant[Math.Max(1, args.Length)];
        ComVariant answer = default;
        Failure failure = default;
        try
        {
            // Los argumentos van del último al primero.
            for (int i = 0; i < args.Length; i++) values[args.Length - 1 - i] = From(args[i]);
            fixed (ComVariant* first = values)
            {
                int put = PutName;
                bool sets = how is PropertyPut or PropertyPutRef;
                var all = new Arguments { Values = args.Length == 0 ? null : first, Count = (uint)args.Length, Names = sets ? &put : null, Named = sets ? 1u : 0 };
                result = ((delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, int, ushort, Arguments*, ComVariant*, Failure*, uint*, int>)table[6])
                    (_object, id, &none, English, how, &all, sets ? null : &answer, &failure, null);
            }
            if (result == Failed)
            {
                if (failure.Fill != null) _ = failure.Fill(&failure);
                string said = failure.Description == IntPtr.Zero ? "" : Marshal.PtrToStringBSTR(failure.Description);
                throw new COMException($"{name}: {said}", failure.Result != 0 ? failure.Result : result);
            }
            if (result < 0) throw new COMException(name, result);
            return To(ref answer);
        }
        finally
        {
            foreach (ref ComVariant v in values.AsSpan()) v.Dispose();
            answer.Dispose();
            foreach (IntPtr text in (ReadOnlySpan<IntPtr>)[failure.Source, failure.Description, failure.Help]) Marshal.FreeBSTR(text);
        }
    }

    private static ComVariant From(object value)
    {
        switch (value)
        {
            case string text: return ComVariant.Create(text);
            case int number: return ComVariant.Create(number);
            case bool yes: return ComVariant.Create(yes);
            case double real: return ComVariant.Create(real);
            case Missing: return ComVariant.CreateRaw(VarEnum.VT_ERROR, NoArgument);
            case Automation other:
                Marshal.AddRef(other._object);
                return ComVariant.CreateRaw(VarEnum.VT_DISPATCH, other._object);
            default: throw new ArgumentException(T($"no se puede pasar un {value.GetType().Name}"));
        }
    }

    private object? To(ref ComVariant v)
    {
        switch (v.VarType)
        {
            case VarEnum.VT_BSTR: return v.As<string>();
            case VarEnum.VT_BOOL: return v.As<bool>();
            case VarEnum.VT_I4 or VarEnum.VT_INT or VarEnum.VT_UI4 or VarEnum.VT_UINT or VarEnum.VT_ERROR: return v.GetRawDataRef<int>();
            case VarEnum.VT_I2: return (int)v.GetRawDataRef<short>();
            case VarEnum.VT_UI2: return (int)v.GetRawDataRef<ushort>();
            case VarEnum.VT_UI1: return (int)v.GetRawDataRef<byte>();
            case VarEnum.VT_I1: return (int)v.GetRawDataRef<sbyte>();
            case VarEnum.VT_R8: return v.GetRawDataRef<double>();
            case VarEnum.VT_R4: return (double)v.GetRawDataRef<float>();
            case VarEnum.VT_DISPATCH or VarEnum.VT_UNKNOWN when v.GetRawDataRef<IntPtr>() is var other && other != IntPtr.Zero:
                return Marshal.QueryInterface(other, Dispatch, out IntPtr taken) < 0 ? null : new Automation(taken, _made);
            default: return null;
        }
    }

    /// <summary>Un argumento que no se dice.</summary>
    public sealed class Missing { public static readonly Missing Value = new(); private Missing() { } }

    /// <summary>Suelta este objeto y, si es el que se creó, todo lo que ha salido de él.</summary>
    public void Dispose()
    {
        bool root = !_made.Contains(this);
        if (root) { for (int i = _made.Count - 1; i >= 0; i--) _made[i].Release(); _made.Clear(); }
        Release();
    }

    private void Release()
    {
        if (_object != IntPtr.Zero) Marshal.Release(_object);
        _object = IntPtr.Zero;
    }
}
