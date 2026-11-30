using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace WSLBox
{
    internal static class WslSetup
    {
        private static readonly Dictionary<string, Task<ImageSource>> icons =
            new Dictionary<string, Task<ImageSource>>(StringComparer.OrdinalIgnoreCase);

        internal static Task<ImageSource> DistributionIcon(string distro, string icon)
        {
            if (String.IsNullOrEmpty(distro)) return Task.FromResult<ImageSource>(null);
            lock (icons)
            {
                Task<ImageSource> load;
                if (!icons.TryGetValue(distro, out load))
                {
                    load = Task.Run(() => LoadDistributionIcon(distro, icon));
                    icons.Add(distro, load);
                }
                return load;
            }
        }

        private static ImageSource LoadDistributionIcon(string distro, string icon)
        {
            if (!String.IsNullOrEmpty(icon))
            {
                try
                {
                    using (var stream = File.OpenRead(Paths.Unc(distro, icon)))
                    {
                        if (stream.Length <= 10 * 1024 * 1024)
                        {
                            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                            BitmapFrame image = decoder.Frames.OrderByDescending(frame => frame.PixelWidth).FirstOrDefault();
                            if (image != null) { image.Freeze(); return image; }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException
                        || ex is FormatException || ex is NotSupportedException)) throw;
                }
            }
            try
            {
                string family = PackageFamily(distro);
                string appId = String.IsNullOrEmpty(family) ? null : InstalledAppId(family);
                return appId == null ? null : ShellTransfer.AppIcon(appId);
            }
            catch (Exception ex)
            {
                if (!(ex is COMException || ex is TargetInvocationException || ex is UnauthorizedAccessException
                    || ex is System.Security.SecurityException || ex is InvalidCastException || ex is MissingMemberException)) throw;
                return null;
            }
        }

        private static string PackageFamily(string distro)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
            {
                if (key == null) return null;
                foreach (string name in key.GetSubKeyNames())
                    using (var registration = key.OpenSubKey(name))
                    {
                        if (registration != null && String.Equals(registration.GetValue("DistributionName") as string, distro,
                            StringComparison.OrdinalIgnoreCase))
                            return registration.GetValue("PackageFamilyName") as string;
                    }
                return null;
            }
        }

        private static string InstalledAppId(string family)
        {
            Type shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return null;
            object shell = null, folder = null, items = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                folder = shellType.InvokeMember("NameSpace", BindingFlags.InvokeMethod, null, shell, new object[] { "shell:AppsFolder" });
                if (folder == null) return null;
                items = folder.GetType().InvokeMember("Items", BindingFlags.InvokeMethod, null, folder, null);
                var applications = items as IEnumerable;
                if (applications == null) return null;
                foreach (object item in applications)
                {
                    if (item == null) continue;
                    try
                    {
                        string path = item.GetType().InvokeMember("Path", BindingFlags.GetProperty, null, item, null) as string;
                        if (path != null && path.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase)) return path;
                    }
                    finally { if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item); }
                }
                return null;
            }
            finally
            {
                foreach (object value in new[] { items, folder, shell })
                    if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
            }
        }

        public static Task<string[]> Distributions()
        {
            return Task.Run(() => {
                using (var process = Process.Start(new ProcessStartInfo("wsl.exe", "--list --quiet") {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                }))
                {
                    var output = Read(process.StandardOutput.BaseStream);
                    var errors = Read(process.StandardError.BaseStream);
                    if (!process.WaitForExit(12000)) { try { process.Kill(); } catch (InvalidOperationException) { } throw new IOException(L10n.T("ui.timed_out_loading_distributions_try_again")); }
                    if (!Task.WaitAll(new Task[] { output, errors }, 3000)) throw new IOException(L10n.T("ui.timed_out_reading_the_distribution_list"));
                    if (process.ExitCode != 0) throw new IOException(L10n.T("ui.could_not_load_wsl_distributions") + Decode(errors.Result));
                    return ParseDistributions(Decode(output.Result));
                }
            });
        }
        private static async Task<byte[]> Read(Stream stream)
        {
            using (var memory = new MemoryStream()) { await stream.CopyToAsync(memory); return memory.ToArray(); }
        }
        private static string Decode(byte[] bytes)
        {
            return (bytes.Take(512).Any(b => b == 0) || (bytes.Length > 1 && bytes[0] == 255 && bytes[1] == 254)
                ? Encoding.Unicode : Encoding.UTF8).GetString(bytes).Trim('\ufeff', '\0');
        }
        internal static string[] ParseDistributions(string value)
        {
            return value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim('\ufeff', '\0', ' ', '\t')).Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        public static string DefaultDistribution()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
            {
                string id = key == null ? null : key.GetValue("DefaultDistribution") as string;
                using (var distro = String.IsNullOrEmpty(id) ? null : key.OpenSubKey(id))
                    return distro == null ? null : distro.GetValue("DistributionName") as string;
            }
        }
        public static Task<Reply> CheckFolder(WslClient client, string distro, string value)
        {
            string path = Paths.FolderInput(distro, value);
            return client.Run(distro, path[0] == '/' ? "folder-info" : "windows-folder-info", path);
        }
    }

    // IFileDialog's native vtable order, through GetResult.
    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFolderDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(uint count, IntPtr types);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName(out IntPtr name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IShellItem item);
    }
    internal static class FolderPicker
    {
        public static string Pick(Window owner, string distro, string initialPath)
        {
            IFolderDialog dialog = null;
            IShellItem initial = null, selected = null;
            try
            {
                dialog = (IFolderDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")));
                uint options; dialog.GetOptions(out options);
                dialog.SetOptions(options | 0x20 | 0x40 | 0x800 | 0x02000000); // pick folders, filesystem, existing path, don't add to recent
                dialog.SetTitle(L10n.F("settings.picker_title", distro));
                dialog.SetOkButtonLabel(L10n.T("ui.select_folder"));
                try { initial = ShellTransfer.CreateItem(initialPath); }
                catch (COMException) { initial = ShellTransfer.CreateItem(Paths.Unc(distro, "/")); }
                dialog.SetFolder(initial);
                int result = dialog.Show(new WindowInteropHelper(owner).Handle);
                if (result == unchecked((int)0x800704C7)) return null;
                Marshal.ThrowExceptionForHR(result);
                dialog.GetResult(out selected);
                IntPtr name; selected.GetDisplayName(0x80058000, out name); // SIGDN_FILESYSPATH
                try { return Marshal.PtrToStringUni(name); }
                finally { Marshal.FreeCoTaskMem(name); }
            }
            finally
            {
                if (selected != null) Marshal.ReleaseComObject(selected);
                if (initial != null) Marshal.ReleaseComObject(initial);
                if (dialog != null) Marshal.ReleaseComObject(dialog);
            }
        }
    }
}
