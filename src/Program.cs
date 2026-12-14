// Format3DS - Program.cs: punto de entrada y progreso en la barra de tareas de Windows.

using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

// Información de versión completa (Propiedades → Detalles del .exe). Un ejecutable con metadatos
// coherentes y sin empaquetar/ofuscar es lo que esperan los antivirus de una aplicación legítima.
[assembly: System.Reflection.AssemblyTitle("Format3DS - Formateador FAT32 para microSD de Nintendo 3DS")]
[assembly: System.Reflection.AssemblyDescription("Formatea tarjetas microSD en FAT32 (MBR, clúster de 32 KB) para Nintendo 3DS.")]
[assembly: System.Reflection.AssemblyCompany("Format3DS")]
[assembly: System.Reflection.AssemblyProduct("Format3DS")]
[assembly: System.Reflection.AssemblyCopyright("© 2026 Format3DS")]
[assembly: System.Reflection.AssemblyTrademark("")]
[assembly: System.Reflection.AssemblyConfiguration("Release")]
[assembly: System.Reflection.AssemblyVersion("1.0.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.1.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.0.1")]
[assembly: System.Resources.NeutralResourcesLanguage("es")]
[assembly: System.Runtime.InteropServices.ComVisible(false)]

namespace Format3DS
{
    internal static class Program
    {
        public const string Version = "1.0.1";

        [STAThread]
        private static int Main(string[] args)
        {
            // Sin cuadros de "No hay disco en la unidad" al consultar lectores vacíos.
            Native.SetErrorMode(Native.SEM_FAILCRITICALERRORS | Native.SEM_NOOPENFILEERRORBOX);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                MessageBox.Show("Error inesperado:\r\n\r\n" + e.Exception, "Format3DS", MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            };

            if (!IsAdministrator())
            {
                MessageBox.Show("Format3DS necesita permisos de administrador para escribir directamente en la tarjeta." +
                                "\r\n\r\nHaz clic derecho sobre el programa y elige \"Ejecutar como administrador\".",
                    "Format3DS", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }

            bool created;
            using (Mutex single = new Mutex(true, "Local\\Format3DS.SingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("Format3DS ya está abierto.", "Format3DS", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 2;
                }
                Application.Run(new MainForm());
            }
            return 0;
        }

        private static bool IsAdministrator()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Progreso en el botón de la barra de tareas (ITaskbarList3).</summary>
    internal static class TaskbarProgress
    {
        public enum State { None = 0, Indeterminate = 1, Normal = 2, Error = 4, Paused = 8 }

        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList3
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
            void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
            void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
            void SetProgressState(IntPtr hwnd, State state);
        }

        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
        private class TaskbarInstance { }

        private static ITaskbarList3 instance;
        private static bool failed;

        private static ITaskbarList3 Get()
        {
            if (instance == null && !failed)
            {
                try
                {
                    instance = (ITaskbarList3)new TaskbarInstance();
                    instance.HrInit();
                }
                catch { failed = true; instance = null; }
            }
            return instance;
        }

        public static void Set(IntPtr hwnd, State state, double fraction)
        {
            try
            {
                ITaskbarList3 t = Get();
                if (t == null) return;
                t.SetProgressState(hwnd, state);
                if (state == State.Normal || state == State.Error || state == State.Paused)
                    t.SetProgressValue(hwnd, (ulong)(Math.Max(0, Math.Min(1, fraction)) * 1000), 1000);
            }
            catch { failed = true; instance = null; }
        }
    }
}
