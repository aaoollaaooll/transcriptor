using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Transcriptor;

/// <summary>
/// Una sola ventana del programa: si ya está abierto y se abre otro archivo con él
/// (doble clic, «Abrir con…», arrastrar al ícono), el archivo se manda a la ventana que ya existe.
/// Así el guardado automático no se pisa entre dos ventanas. La comunicación es solo dentro
/// de esta computadora y solo con el mismo usuario de Windows.
/// </summary>
static class SingleInstance
{
    static Mutex? _mutex; // se guarda para que no se libere mientras el programa está abierto

    static string Key => "Transcriptor-" + (WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName);

    /// <summary>true si esta es la primera ventana del programa.</summary>
    public static bool TryBecomePrimary()
    {
        try
        {
            _mutex = new Mutex(true, @"Local\" + Key, out bool created);
            return created;
        }
        catch { return true; }
    }

    /// <summary>Manda los archivos a la ventana que ya está abierta. false si no respondió.</summary>
    public static bool SendToPrimary(IEnumerable<string> args)
    {
        try
        {
            AllowSetForegroundWindow(-1); // permite que la otra ventana pase al frente
            using var pipe = new NamedPipeClientStream(".", Key, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            string text = string.Join("\n", args.Select(FullPath));
            pipe.Write(Encoding.UTF8.GetBytes(text));
            pipe.Flush();
            return true;
        }
        catch { return false; }
    }

    /// <summary>Espera archivos de otras ventanas que se intenten abrir (se llama desde el hilo de la ventana).</summary>
    public static async void Listen(Action<string[]> onFiles)
    {
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(Key, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync();
                using var ms = new MemoryStream();
                var buffer = new byte[8192];
                int read;
                while ((read = await server.ReadAsync(buffer)) > 0 && ms.Length < 1_000_000)
                    ms.Write(buffer, 0, read);
                var files = Encoding.UTF8.GetString(ms.ToArray())
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                onFiles(files);
            }
            catch
            {
                await Task.Delay(1000);
            }
        }
    }

    static string FullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);
}
