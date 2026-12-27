/* Fettle.exe: starts .NET, like the starter that comes with the .NET SDK, but first removes the variables that make
   .NET load other code. Any program can set them for its user, and Fettle may be running as administrator.
   It must happen here, because .NET reads them before the first line of C# runs. */
#include <windows.h>
#include <wchar.h>

/* The .NET SDK writes the name of the app over this text and copies the icon, version and manifest into this file. */
static volatile const char app_name[1025] = "c3ab8ff13720e8ad9047dd39466b3c8974e592c2fa383d4a3960714caef0c4f2";

typedef int(__cdecl *start_app)(int, const wchar_t **, const wchar_t *, const wchar_t *, const wchar_t *);

static const wchar_t *const refused[] = {L"DOTNET_", L"COMPLUS_", L"CORECLR_", L"COREHOST_", L"COR_"};

static void clean_environment(void)
{
    wchar_t *all = GetEnvironmentStringsW(), *item, *end;
    if (!all) ExitProcess(3);
    for (item = all; *item; item += wcslen(item) + 1)
        for (int i = 0; i < (int)(sizeof refused / sizeof *refused); i++)
            if (_wcsnicmp(item, refused[i], wcslen(refused[i])) == 0 && (end = wcschr(item, L'=')) != NULL)
            {
                wchar_t *name = _wcsdup(item);
                if (!name) ExitProcess(3);
                name[end - item] = 0;
                if (!SetEnvironmentVariableW(name, NULL)) ExitProcess(3);
                free(name);
                break;
            }
    FreeEnvironmentStringsW(all);
    /* Closes the channel through which other programs can debug .NET or load a profiler into it. */
    if (!SetEnvironmentVariableW(L"DOTNET_EnableDiagnostics", L"0")) ExitProcess(3);
}

static int fail(void)
{
    MessageBoxW(NULL, L"Some of Fettle's files are missing. Install Fettle again.", L"Fettle", MB_ICONERROR);
    return 2;
}

int wmain(int argc, const wchar_t **argv)
{
    static wchar_t exe[32768], folder[32768], file[32768], app[32768], name[1025];
    DWORD length = GetModuleFileNameW(NULL, exe, 32768);
    wchar_t *slash;
    char plain[1025];
    HMODULE host;
    start_app start;

    clean_environment();
    SetDllDirectoryW(L"");
    if (length == 0 || length >= 32000) return fail();
    wcscpy_s(folder, 32768, exe);
    if (!(slash = wcsrchr(folder, L'\\'))) return fail();
    slash[1] = 0;
    for (int i = 0; i < 1025; i++) plain[i] = app_name[i];
    if (!MultiByteToWideChar(CP_UTF8, 0, plain, -1, name, 1025)) return fail();
    if (swprintf_s(file, 32768, L"%shostfxr.dll", folder) < 0 || swprintf_s(app, 32768, L"%s%s", folder, name) < 0) return fail();
    host = LoadLibraryExW(file, NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!host || !(start = (start_app)(void *)GetProcAddress(host, "hostfxr_main_startupinfo"))) return fail();
    return start(argc, argv, exe, folder, app);
}
