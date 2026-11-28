#include <windows.h>
#include <shlobj.h>
#include <string>
#include <vector>

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    wchar_t module[32768], local[MAX_PATH];
    if (!GetModuleFileNameW(nullptr, module, 32768) || FAILED(SHGetFolderPathW(nullptr, CSIDL_LOCAL_APPDATA, nullptr, 0, local))) return 10;
    const std::wstring executable(module);
    const auto dash = executable.rfind(L'-');
    if (dash == std::wstring::npos || executable.size() - dash != 37) return 11;
    const auto id = executable.substr(dash + 1, 32);
    if (id.find_first_not_of(L"0123456789abcdef") != std::wstring::npos) return 12;
    const auto root = std::wstring(local) + L"\\ArcaEnvironmentLab\\" + id;
    const auto state = root + L"\\Restored User State\\state.txt";
    int argumentCount = 0;
    auto arguments = CommandLineToArgvW(GetCommandLineW(), &argumentCount);
    const bool argumentsOk = arguments != nullptr && argumentCount == 2 && std::wstring(arguments[1]) == L"--profile=" + state;
    const std::wstring suppliedState = argumentsOk ? std::wstring(arguments[1]).substr(10) : L"";
    if (arguments != nullptr) LocalFree(arguments);
    wchar_t currentDirectory[32768] = {};
    const auto directoryLength = GetCurrentDirectoryW(32768, currentDirectory);
    const bool workingDirectoryOk = directoryLength > 0 && directoryLength < 32768 && std::wstring(currentDirectory) == root + L"\\NewInstall";
    HANDLE file = argumentsOk ? CreateFileW(suppliedState.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr) : INVALID_HANDLE_VALUE;
    char data[1024] = {}; DWORD count = 0;
    const bool read = file != INVALID_HANDLE_VALUE && ReadFile(file, data, sizeof(data), &count, nullptr);
    if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
    const bool fileOk = read && std::string(data, count) == "Arca fixture state: 中文\n";
    const auto subkey = L"Software\\ArcaEnvironmentLab\\" + id + L"\\State";
    wchar_t layout[128] = {}, dataFolder[32768] = {}; DWORD size = sizeof(layout), zoom = 0, zoomSize = sizeof(zoom), folderSize = sizeof(dataFolder);
    const bool layoutOk = RegGetValueW(HKEY_CURRENT_USER, subkey.c_str(), L"Layout", RRF_RT_REG_SZ, nullptr, layout, &size) == ERROR_SUCCESS &&
        std::wstring(layout) == L"保留的窗口布局";
    const bool zoomOk = RegGetValueW(HKEY_CURRENT_USER, subkey.c_str(), L"Zoom", RRF_RT_REG_DWORD, nullptr, &zoom, &zoomSize) == ERROR_SUCCESS && zoom == 125;
    const bool pathOk = RegGetValueW(HKEY_CURRENT_USER, subkey.c_str(), L"DataFolder", RRF_RT_REG_SZ, nullptr, dataFolder, &folderSize) == ERROR_SUCCESS &&
        std::wstring(dataFolder) == root + L"\\Restored User State";
    const bool registryOk = layoutOk && zoomOk && pathOk;
    const auto result = root + L"\\probe-result.txt";
    HANDLE output = CreateFileW(result.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, 0, nullptr);
    const bool passed = fileOk && registryOk && argumentsOk && workingDirectoryOk;
    const std::string message = passed ? "PASS restored executable read mapped profile argument, installation-root working directory, user data and typed registry settings" :
        "FAIL file=" + std::to_string(fileOk) + " layout=" + std::to_string(layoutOk) +
        " zoom=" + std::to_string(zoomOk) + " mappedPath=" + std::to_string(pathOk) +
        " arguments=" + std::to_string(argumentsOk) + " workingDirectory=" + std::to_string(workingDirectoryOk);
    if (output == INVALID_HANDLE_VALUE) return 13;
    const bool reported = WriteFile(output, message.data(), static_cast<DWORD>(message.size()), &count, nullptr) && count == message.size() && FlushFileBuffers(output);
    CloseHandle(output);
    if (!reported) return 14;
    return passed ? 0 : 1;
}
