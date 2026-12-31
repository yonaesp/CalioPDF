using System.Runtime.CompilerServices;

namespace CalioPdf.Core;

/// <summary>Topes para lo que viene de fuera: un PDF, una hoja o una imagen hechos con mala idea no pueden colgar el programa ni agotar la memoria.</summary>
public static class Limits
{
    /// <summary>Lo más grande que se abre como imagen, en puntos: 100 millones son 400 MB de memoria.</summary>
    public const long Pixels = 100_000_000;

    /// <summary>Se llama al entrar en algo que puede llevar dentro otro igual. Sin pila, el programa se cierra sin que nadie pueda evitarlo; así es un
    /// error como otro cualquiera, y se dice.</summary>
    public static void Deep()
    {
        try { RuntimeHelpers.EnsureSufficientExecutionStack(); }
        catch (InsufficientExecutionStackException) { throw new NotSupportedException(T("tiene demasiadas cosas metidas unas dentro de otras.")); }
    }

    /// <summary>Ninguna expresión regular del programa pasa de aquí: algunas, con un texto hecho a propósito, no acabarían nunca.</summary>
    [ModuleInitializer]
    internal static void Start() => AppContext.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromSeconds(3));
}
