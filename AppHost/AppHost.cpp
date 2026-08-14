#if !defined(_M_X64)
#error AIPromptManager launcher currently supports x64 only.
#endif

#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <stdlib.h>

#include <algorithm>
#include <exception>
#include <filesystem>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace
{
    enum class ExitCode : int
    {
        Success = 0,
        ExecutablePathFailure = 10,
        DistributionLayoutFailure = 11,
        CommandLineFailure = 12,
        ProcessCreationFailure = 13,
        UnexpectedNativeFailure = 14,
    };

    constexpr std::size_t MaximumCommandLineCharacters = 32767;

    static_assert(sizeof(void*) == 8, "The launcher ABI is x64-only.");

    std::wstring FormatWindowsError(const DWORD error)
    {
        wchar_t* buffer = nullptr;
        const DWORD length = FormatMessageW(
            FORMAT_MESSAGE_ALLOCATE_BUFFER |
                FORMAT_MESSAGE_FROM_SYSTEM |
                FORMAT_MESSAGE_IGNORE_INSERTS,
            nullptr,
            error,
            0,
            reinterpret_cast<wchar_t*>(&buffer),
            0,
            nullptr);

        std::wstring message;
        if (length != 0 && buffer != nullptr)
        {
            message.assign(buffer, length);
            LocalFree(buffer);

            while (!message.empty() &&
                   (message.back() == L'\r' || message.back() == L'\n'))
            {
                message.pop_back();
            }
        }
        else
        {
            if (buffer != nullptr)
            {
                LocalFree(buffer);
            }

            message = L"Unknown Windows error";
        }

        message.append(L" (Win32 ");
        message.append(std::to_wstring(error));
        message.push_back(L')');
        return message;
    }

    int ReportFailure(
        const ExitCode code,
        const std::wstring_view summary,
        const std::wstring_view details = {}) noexcept
    {
        try
        {
            std::wstring message(summary);
            if (!details.empty())
            {
                message.append(L"\r\n\r\n");
                message.append(details);
            }

            message.append(L"\r\n\r\nLauncher exit code: ");
            message.append(std::to_wstring(static_cast<int>(code)));
            OutputDebugStringW(message.c_str());
            MessageBoxW(
                nullptr,
                message.c_str(),
                L"AI 提示词管理器无法启动",
                MB_OK | MB_ICONERROR | MB_SETFOREGROUND | MB_TASKMODAL);
        }
        catch (...)
        {
            constexpr wchar_t FallbackMessage[] =
                L"AI 提示词管理器无法启动。请确认发布目录完整后重试。";
            OutputDebugStringW(FallbackMessage);
            MessageBoxW(
                nullptr,
                FallbackMessage,
                L"AI 提示词管理器无法启动",
                MB_OK | MB_ICONERROR | MB_SETFOREGROUND | MB_TASKMODAL);
        }

        return static_cast<int>(code);
    }

    std::optional<std::filesystem::path> GetExecutablePath(std::wstring& error)
    {
        std::vector<wchar_t> buffer(1024);
        while (buffer.size() <= MaximumCommandLineCharacters)
        {
            SetLastError(ERROR_SUCCESS);
            const DWORD length = GetModuleFileNameW(
                nullptr,
                buffer.data(),
                static_cast<DWORD>(buffer.size()));
            if (length == 0)
            {
                error = FormatWindowsError(GetLastError());
                return std::nullopt;
            }

            if (length < buffer.size())
            {
                std::filesystem::path path(std::wstring(buffer.data(), length));
                if (!path.is_absolute())
                {
                    error = L"GetModuleFileNameW did not return an absolute path.";
                    return std::nullopt;
                }

                return path;
            }

            if (buffer.size() == MaximumCommandLineCharacters)
            {
                break;
            }

            const std::size_t next_size =
                (std::min)(buffer.size() * 2, MaximumCommandLineCharacters);
            buffer.resize(next_size);
        }

        error = L"The launcher path exceeds the supported Windows path length.";
        return std::nullopt;
    }

    class UniqueHandle final
    {
    public:
        explicit UniqueHandle(const HANDLE value = nullptr) noexcept : value_(value)
        {
        }

        UniqueHandle(const UniqueHandle&) = delete;
        UniqueHandle& operator=(const UniqueHandle&) = delete;

        ~UniqueHandle()
        {
            if (value_ != nullptr && value_ != INVALID_HANDLE_VALUE)
            {
                CloseHandle(value_);
            }
        }

        HANDLE Get() const noexcept
        {
            return value_;
        }

    private:
        HANDLE value_;
    };

    bool IsRegularDiskFile(
        const std::filesystem::path& path,
        std::wstring& error)
    {
        const DWORD attributes = GetFileAttributesW(path.c_str());
        if (attributes == INVALID_FILE_ATTRIBUTES)
        {
            error = FormatWindowsError(GetLastError());
            return false;
        }

        if ((attributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
        {
            error = L"The target path is a directory, not an executable file.";
            return false;
        }

        UniqueHandle file(CreateFileW(
            path.c_str(),
            FILE_READ_ATTRIBUTES,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            nullptr,
            OPEN_EXISTING,
            FILE_ATTRIBUTE_NORMAL,
            nullptr));
        if (file.Get() == INVALID_HANDLE_VALUE)
        {
            error = FormatWindowsError(GetLastError());
            return false;
        }

        if (GetFileType(file.Get()) != FILE_TYPE_DISK)
        {
            error = L"The target is not a regular disk file.";
            return false;
        }

        BY_HANDLE_FILE_INFORMATION information{};
        if (!GetFileInformationByHandle(file.Get(), &information))
        {
            error = FormatWindowsError(GetLastError());
            return false;
        }

        if ((information.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
        {
            error = L"The target is not a regular executable file.";
            return false;
        }

        return true;
    }

    void AppendQuotedArgument(
        std::wstring& command_line,
        const std::wstring_view argument)
    {
        if (!command_line.empty())
        {
            command_line.push_back(L' ');
        }

        command_line.push_back(L'"');
        std::size_t backslash_count = 0;

        for (const wchar_t character : argument)
        {
            if (character == L'\\')
            {
                ++backslash_count;
                continue;
            }

            if (character == L'"')
            {
                command_line.append(backslash_count * 2 + 1, L'\\');
                command_line.push_back(L'"');
            }
            else
            {
                command_line.append(backslash_count, L'\\');
                command_line.push_back(character);
            }

            backslash_count = 0;
        }

        command_line.append(backslash_count * 2, L'\\');
        command_line.push_back(L'"');
    }

    bool BuildChildCommandLine(
        const std::filesystem::path& target,
        std::wstring& command_line,
        std::wstring& error)
    {
        if (__argc <= 0 || __wargv == nullptr)
        {
            error = L"The launcher arguments are unavailable.";
            return false;
        }

        AppendQuotedArgument(command_line, target.native());
        for (int index = 1; index < __argc; ++index)
        {
            if (__wargv[index] == nullptr)
            {
                error = L"The launcher command line contains an invalid argument.";
                return false;
            }

            AppendQuotedArgument(command_line, __wargv[index]);
        }

        if (command_line.size() + 1 > MaximumCommandLineCharacters)
        {
            error = L"The forwarded command line exceeds the Windows limit.";
            return false;
        }

        return true;
    }

    int RunLauncher()
    {
        std::wstring error;
        const std::optional<std::filesystem::path> executable =
            GetExecutablePath(error);
        if (!executable.has_value())
        {
            return ReportFailure(
                ExitCode::ExecutablePathFailure,
                L"无法确定启动器的绝对路径。",
                error);
        }

        const std::filesystem::path root = executable->parent_path();
        const std::filesystem::path target =
            root / L"runtime" / L"AIPromptManager.exe";
        if (root.empty() || !root.is_absolute() || !target.is_absolute())
        {
            return ReportFailure(
                ExitCode::ExecutablePathFailure,
                L"无法构造应用程序的绝对路径。",
                target.native());
        }

        if (!IsRegularDiskFile(target, error))
        {
            std::wstring details = L"所需文件：";
            details.append(target.native());
            details.append(L"\r\n\r\n请确认 runtime 目录完整，且目标是普通文件。\r\n");
            details.append(error);
            return ReportFailure(
                ExitCode::DistributionLayoutFailure,
                L"发布目录缺少可启动的应用程序。",
                details);
        }

        std::wstring command_line;
        if (!BuildChildCommandLine(target, command_line, error))
        {
            return ReportFailure(
                ExitCode::CommandLineFailure,
                L"无法转发启动参数。",
                error);
        }

        std::vector<wchar_t> mutable_command_line(
            command_line.begin(),
            command_line.end());
        mutable_command_line.push_back(L'\0');

        STARTUPINFOW startup_info{};
        startup_info.cb = sizeof(startup_info);
        PROCESS_INFORMATION process_info{};

        if (!CreateProcessW(
                target.c_str(),
                mutable_command_line.data(),
                nullptr,
                nullptr,
                FALSE,
                0,
                nullptr,
                root.c_str(),
                &startup_info,
                &process_info))
        {
            const DWORD create_error = GetLastError();
            std::wstring details = L"应用程序：";
            details.append(target.native());
            details.append(L"\r\n工作目录：");
            details.append(root.native());
            details.append(L"\r\n");
            details.append(FormatWindowsError(create_error));
            return ReportFailure(
                ExitCode::ProcessCreationFailure,
                L"无法创建应用程序进程。",
                details);
        }

        UniqueHandle thread(process_info.hThread);
        UniqueHandle process(process_info.hProcess);
        return static_cast<int>(ExitCode::Success);
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    try
    {
        return RunLauncher();
    }
    catch (const std::exception& exception)
    {
        std::wstring details = L"Native exception: ";
        const std::string message(exception.what());
        details.append(message.begin(), message.end());
        return ReportFailure(
            ExitCode::UnexpectedNativeFailure,
            L"原生启动器遇到未处理的错误。",
            details);
    }
    catch (...)
    {
        return ReportFailure(
            ExitCode::UnexpectedNativeFailure,
            L"原生启动器遇到未知错误。");
    }
}
