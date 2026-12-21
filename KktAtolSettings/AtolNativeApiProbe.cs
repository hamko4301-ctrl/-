using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Globalization;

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
        var compatible = candidates.FirstOrDefault(candidate =>
            File.Exists(candidate.NativeLibrary) &&
            File.Exists(candidate.Wrapper) &&
            ReadPeMachine(candidate.NativeLibrary) == processMachine);
        if (compatible is not null)
        {
            lines.Add("ПРОВЕРКА USB-СОЕДИНЕНИЯ (ТОЛЬКО ЧТЕНИЕ)");
            lines.Add(ProbeUsbShiftStatus(compatible));
        }
        else
        {
            lines.Add("USB-проверка пропущена: нет полного комплекта библиотек с подходящей разрядностью.");
        }
        lines.Add("");
        lines.Add("Проверка не открывает/закрывает фискальную смену, не печатает и не создаёт документы.");
        return string.Join(Environment.NewLine, lines);
    }

    private static string ProbeUsbShiftStatus(Candidate candidate)
    {
        object? fptr = null;
        try
        {
            var assembly = Assembly.LoadFrom(candidate.Wrapper);
            var fptrType = assembly.GetType("Atol.Drivers10.Fptr.Fptr", throwOnError: true)!;
            var constantsType = assembly.GetTypes().FirstOrDefault(type =>
                type.Name == "Constants" && type.Namespace == "Atol.Drivers10.Fptr")
                ?? throw new InvalidOperationException("В .NET-обёртке не найден класс Constants.");

            fptr = Activator.CreateInstance(fptrType, candidate.NativeLibrary)
                ?? throw new InvalidOperationException("Не удалось создать экземпляр Native API.");

            var portSetting = GetConstant(constantsType, "LIBFPTR_SETTING_PORT");
            var usbPort = GetConstant(constantsType, "LIBFPTR_PORT_USB");
            Invoke(fptr, "setSingleSetting", portSetting, Convert.ToString(usbPort, CultureInfo.InvariantCulture)!);
            EnsureDriverCallSucceeded(fptr, Invoke(fptr, "applySingleSettings"), "применить настройки USB");
            EnsureDriverCallSucceeded(fptr, Invoke(fptr, "open"), "открыть соединение");

            var dataType = GetConstant(constantsType, "LIBFPTR_PARAM_DATA_TYPE");
            var shiftStateType = GetConstant(constantsType, "LIBFPTR_DT_SHIFT_STATE");
            var shiftStateParam = GetConstant(constantsType, "LIBFPTR_PARAM_SHIFT_STATE");
            var shiftNumberParam = GetConstant(constantsType, "LIBFPTR_PARAM_SHIFT_NUMBER");
            EnsureDriverCallSucceeded(fptr, Invoke(fptr, "setParam", dataType, shiftStateType), "подготовить запрос состояния смены");
            EnsureDriverCallSucceeded(fptr, Invoke(fptr, "queryData"), "получить состояние смены");

            var state = Convert.ToInt32(Invoke(fptr, "getParamInt", shiftStateParam), CultureInfo.InvariantCulture);
            var number = Convert.ToInt32(Invoke(fptr, "getParamInt", shiftNumberParam), CultureInfo.InvariantCulture);
            var closed = Convert.ToInt32(GetConstant(constantsType, "LIBFPTR_SS_CLOSED"), CultureInfo.InvariantCulture);
            var opened = Convert.ToInt32(GetConstant(constantsType, "LIBFPTR_SS_OPENED"), CultureInfo.InvariantCulture);
            var expired = Convert.ToInt32(GetConstant(constantsType, "LIBFPTR_SS_EXPIRED"), CultureInfo.InvariantCulture);
            var stateText = state == closed ? "ЗАКРЫТА" : state == opened ? "ОТКРЫТА" : state == expired ? "ИСТЕКЛА" : "НЕИЗВЕСТНО (" + state + ")";
            return "USB: СВЯЗЬ УСТАНОВЛЕНА. Состояние фискальной смены: " + stateText + "; номер смены: " + number + ".";
        }
        catch (Exception ex)
        {
            var message = ex is TargetInvocationException { InnerException: not null } tie
                ? tie.InnerException?.Message ?? ex.Message : ex.Message;
            if (fptr is not null)
            {
                try
                {
                    var error = Invoke(fptr, "errorDescription");
                    if (error is string text && !string.IsNullOrWhiteSpace(text)) message += " Драйвер: " + text;
                }
                catch { }
            }
            return "USB: СВЯЗЬ НЕ ПОДТВЕРЖДЕНА. " + message;
        }
        finally
        {
            if (fptr is not null)
            {
                try { Invoke(fptr, "close"); } catch { }
                try { Invoke(fptr, "destroy"); } catch { }
            }
        }
    }

    private static object GetConstant(Type constantsType, string name)
    {
        var field = constantsType.GetField(name, BindingFlags.Public | BindingFlags.Static);
        if (field is not null) return field.GetRawConstantValue() ?? field.GetValue(null)!;
        var property = constantsType.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
        if (property is not null) return property.GetValue(null)!;
        throw new MissingMemberException(constantsType.FullName, name);
    }

    private static object? Invoke(object target, string name, params object[] args)
    {
        var apiType = target.GetType().GetInterfaces()
            .FirstOrDefault(type => type.FullName == "Atol.Drivers10.Fptr.IFptr") ?? target.GetType();
        var methods = apiType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.Name == name && method.GetParameters().Length == args.Length);
        foreach (var method in methods)
        {
            try
            {
                var parameters = method.GetParameters();
                var converted = new object?[args.Length];
                for (var index = 0; index < args.Length; index++)
                {
                    var type = Nullable.GetUnderlyingType(parameters[index].ParameterType) ?? parameters[index].ParameterType;
                    converted[index] = type.IsInstanceOfType(args[index])
                        ? args[index]
                        : Convert.ChangeType(args[index], type, CultureInfo.InvariantCulture);
                }
                return method.Invoke(target, converted);
            }
            catch (InvalidCastException) { }
            catch (FormatException) { }
            catch (ArgumentException) { }
        }
        throw new MissingMethodException(target.GetType().FullName, name + "(" + args.Length + " args)");
    }

    private static void EnsureDriverCallSucceeded(object? target, object? result, string operation)
    {
        if (result is not null && Convert.ToInt32(result, CultureInfo.InvariantCulture) < 0)
        {
            var description = "";
            try { description = Convert.ToString(Invoke(target!, "errorDescription"), CultureInfo.InvariantCulture) ?? ""; } catch { }
            throw new InvalidOperationException("Не удалось " + operation + ". " + description);
        }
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
