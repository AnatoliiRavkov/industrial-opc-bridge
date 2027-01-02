using System;
using System.IO;

namespace ModbusOpcServer;

internal static class UiLanguage
{
    internal static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Modbus OPC Bridge");
    private static string PreferenceFile => Path.Combine(Folder, "ui-language.txt");
    internal static string Code { get; private set; } = "ru";

    internal static void Load()
    {
        var language=Environment.GetEnvironmentVariable("SCADORA_LAUNCH_LANGUAGE");
        if(language=="ru"||language=="en"){Code=language;return;}
        try { Code = File.Exists(PreferenceFile) && File.ReadAllText(PreferenceFile).Trim() == "en" ? "en" : "ru"; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void SavePreference(string code)
    {
        if (code != "ru" && code != "en") throw new ArgumentOutOfRangeException(nameof(code));
        Directory.CreateDirectory(Folder);
        File.WriteAllText(PreferenceFile, code);
    }

    internal static string T(string russian, string english) => Code == "en" ? english : russian;
}
