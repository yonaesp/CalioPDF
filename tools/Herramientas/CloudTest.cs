using CalioPdf.Core;

/// <summary>nubes: las carpetas de la nube que encuentra en un Windows, un Mac y un Linux de mentira. No se enseña ninguna cuenta.</summary>
internal static class CloudTest
{
    public static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "nubes-" + Guid.NewGuid().ToString("N"));
        int bad = 0;
        string Make(params string[] parts) { string path = Path.Combine([root, .. parts]); Directory.CreateDirectory(path); return path; }
        void Check(string what, string home, Dictionary<string, string> variables, string[] drives, params string[] want)
        {
            var found = CloudFolders.Find(new CloudFolders.Place(home, Path.Combine(home, "Roaming"), Path.Combine(home, "Local"), variables.GetValueOrDefault, () => drives));
            string got = string.Join(" · ", found.Select(f => f.Name + "=" + Path.GetRelativePath(root, f.Path))), wanted = string.Join(" · ", want);
            bool ok = got == wanted;
            if (!ok) bad++;
            Console.WriteLine(ok ? $"bien  {what}: {(got.Length == 0 ? "ninguna" : got)}" : $"FALLO {what}:\n  sale    {got}\n  se espera {wanted}");
        }

        string win = Make("win"), one = Make("win", "OneDrive"), work = Make("win", "OneDrive - Empresa SL"), g = Make("unidad-g"), box = Make("win", "Dropbox");
        string unused = Make("nuevo"); File.WriteAllText(Path.Combine(Make("nuevo", "OneDrive"), "desktop.ini"), "");
        foreach (string used in new[] { one, work }) File.WriteAllText(Path.Combine(used, "nota.txt"), "");
        Make("win", "iCloudDrive"); Make("win", "Local", "Dropbox"); Make("win", "Mi unidad");
        File.WriteAllText(Path.Combine(win, "Local", "Dropbox", "info.json"), $$$"""{"personal": {"path": "{{{box}}}", "host": 1}, "business": {"path": "{{{root}}}/no-existe"}}""");
        Check("Windows con las cuatro", win, new() { ["OneDrive"] = work, ["OneDriveConsumer"] = one, ["OneDriveCommercial"] = work }, [g],
            "OneDrive=win/OneDrive", "OneDrive - Empresa SL=win/OneDrive - Empresa SL", "Google Drive=unidad-g", "iCloud Drive=win/iCloudDrive", "Dropbox=win/Dropbox");
        Check("Google Drive sin unidad propia", win, [], [], "OneDrive=win/OneDrive", "Google Drive=win/Mi unidad", "iCloud Drive=win/iCloudDrive", "Dropbox=win/Dropbox");

        Check("OneDrive de fábrica, sin usar", unused, new() { ["OneDrive"] = Path.Combine(unused, "OneDrive") }, []);

        string mac = Make("mac");
        Make("mac", "Library", "CloudStorage", "GoogleDrive-alguien@example.com"); Make("mac", "Library", "CloudStorage", "OneDrive-Personal"); Make("mac", "Library", "CloudStorage", "Dropbox");
        Make("mac", "Library", "CloudStorage", "Otra"); Make("mac", "Library", "Mobile Documents", "com~apple~CloudDocs");
        Check("Mac", mac, [], [], "iCloud Drive=mac/Library/Mobile Documents/com~apple~CloudDocs", "Dropbox=mac/Library/CloudStorage/Dropbox",
            "Google Drive=mac/Library/CloudStorage/GoogleDrive-alguien@example.com", "OneDrive=mac/Library/CloudStorage/OneDrive-Personal");

        string linux = Make("linux");
        Make("linux", ".dropbox");
        File.WriteAllText(Path.Combine(linux, ".dropbox", "info.json"), "{ esto no es json");
        Check("Linux sin nada, con un info.json roto", linux, new() { ["OneDrive"] = "" }, []);
        Check("Una variable que apunta a donde ya no hay nada", linux, new() { ["OneDrive"] = Path.Combine(root, "borrada") }, [Path.Combine(root, "expulsada")]);
        Directory.Delete(root, true);
        Console.WriteLine(bad > 0 ? $"FALLO   nubes: {bad} mal" : "bien    nubes");
        return bad > 0 ? 1 : 0;
    }
}
