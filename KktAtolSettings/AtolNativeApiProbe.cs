using System.Diagnostics;
using System.IO;

namespace KktAtolSettings;

internal static class AtolNativeApiProbe
{
    private sealed record Candidate(string Root, string NativeLibrary, string Wrapper);

    public static string Run()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var candidates = new List<Candidate>();
        foreach (var root in roots)
        {
            var kktRoot = Path.Combine(root, "ATOL", "Drivers10", "KKT");
            if (!Directory.Exists(kktRoot)) continue;

            var native = Path.Combine(kktRoot, "fptr10.dll");
            var wrapper = Path.Combine(kktRoot, "langs", "netcore", "Atol.Drivers10.Fptr.dll");
            if (File.Exists(native) || File.Exists(wrapper))
                candidates.Add(new Candidate(kktRoot, native, wrapper));
        }

        if (candidates.Count == 0)
            return "Native API не найден в стандартных каталогах Program Files.\nПроверьте папку ATOL\\Drivers10\\KKT.";

        var processMachine = Environment.Is64BitProcess ? "x64" : "x86";
        var lines = new List<string>
        {
            "ПРОВЕРКА ATOL NATIVE API",
            "Разрядность процесса утилиты: " + processMachine,
            "Проверка выполняется только чтением файлов. ККТ не открывается."
        };

        var complete = false;
        foreach (var candidate in candidates)
        {
            lines.Add("");
            lines.Add("Каталог: " + candidate.Root);
            if (File.Exists(candidate.NativeLibrary))
            {
                var machine = ReadPeMachine(candidate.NativeLibrary);
                var version = FileVersionInfo.GetVersionInfo(candidate.NativeLibrary).FileVersion ?? "не указана";
                lines.Add("fptr10.dll: " + candidate.NativeLibrary);
                lines.Add("Версия файла: " + version);
                lines.Add("Архитектура нативной библиотеки: " + machine);
                if (machine != "unknown" && machine != processMachine)
                    lines.Add("НЕСОВМЕСТИМА: библиотека " + machine + ", приложение " + processMachine + ".");
            }
            else lines.Add("fptr10.dll: НЕ НАЙДЕНА");

            if (File.Exists(candidate.Wrapper))
            {
                var version = FileVersionInfo.GetVersionInfo(candidate.Wrapper).FileVersion ?? "не указана";
                lines.Add("Atol.Drivers10.Fptr.dll: " + candidate.Wrapper);
                lines.Add("Версия .NET-обёртки: " + version);
            }
            else lines.Add("Atol.Drivers10.Fptr.dll: НЕ НАЙДЕНА");

            if (File.Exists(candidate.NativeLibrary) && File.Exists(candidate.Wrapper) &&
                ReadPeMachine(candidate.NativeLibrary) == processMachine)
                complete = true;
        }

        lines.Insert(3, complete
            ? "Native API найден: основной модуль и .NET-обёртка присутствуют, разрядность нативной библиотеки совпадает."
            : "Полный совместимый комплект для текущего процесса не подтверждён.");
        lines.Add("");
        lines.Add("Важно: наличие файлов не доказывает связь с АТОЛ 77Ф. Следующий этап — открыть соединение по USB и выполнить только запросы состояния.");
        return string.Join(Environment.NewLine, lines);
    }

    private static string ReadPeMachine(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt16() != 0x5A4D) return "unknown";
            stream.Position = 0x3C;
            var peOffset = reader.ReadInt32();
            if (peOffset < 0 || peOffset > stream.Length - 6) return "unknown";
            stream.Position = peOffset;
            if (reader.ReadUInt32() != 0x00004550) return "unknown";
            return reader.ReadUInt16() switch
            {
                0x014c => "x86",
                0x8664 => "x64",
                0xAA64 => "arm64",
                _ => "unknown"
            };
        }
        catch { return "unknown"; }
    }
}
