// Standalone Windows SDK experiment. Not linked into AppShelf.
#include <windows.h>
#include <notificationactivationcallback.h>
#include <wrl.h>
#include <wrl/implements.h>
#include <iostream>
#include <string>
#include <vector>
#include <mutex>
#include <winrt/base.h>
#include <winrt/Windows.Data.Xml.Dom.h>
#include <winrt/Windows.UI.Notifications.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <propkey.h>
#include <propvarutil.h>
#include <wrl/client.h>
#include <chrono>
#include <condition_variable>
#include <stdexcept>

using Microsoft::WRL::ComPtr;
using Microsoft::WRL::RuntimeClass;
using Microsoft::WRL::RuntimeClassFlags;
using Microsoft::WRL::ClassicCom;
using namespace winrt::Windows::UI::Notifications;
using namespace winrt::Windows::Data::Xml::Dom;

struct State {
    std::wstring app;
    std::mutex mutex;
    std::condition_variable signal;
    std::vector<std::wstring> accepted;
    HRESULT Accept(PCWSTR aumid, PCWSTR args) {
        if (!aumid || app != aumid || !args) return E_INVALIDARG;
        std::wstring token(args);
        if (token != L"probe:A" && token != L"probe:B") return E_INVALIDARG;
        std::lock_guard<std::mutex> lock(mutex);
        for (const auto& old : accepted) if (old == token) return S_FALSE;
        accepted.push_back(token);
        signal.notify_all();
        return S_OK;
    }
};

class Activator final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, INotificationActivationCallback> {
    State* state;
public:
    explicit Activator(State* s) : state(s) {}
    IFACEMETHODIMP Activate(LPCWSTR app, LPCWSTR args,
        const NOTIFICATION_USER_INPUT_DATA*, ULONG) override {
        try { return state->Accept(app, args); }
        catch (...) { return E_FAIL; }
    }
};
class Factory final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IClassFactory> {
    State* state;
public:
    explicit Factory(State* s) : state(s) {}
    IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID iid, void** object) override {
        if (!object) return E_POINTER;
        *object = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto instance = Microsoft::WRL::Make<Activator>(state);
        return instance ? instance->QueryInterface(iid, object) : E_OUTOFMEMORY;
    }
    IFACEMETHODIMP LockServer(BOOL) override { return S_OK; }
};
static std::wstring GuidText(const GUID& id) {
    wchar_t buffer[40]{};
    if (!StringFromGUID2(id, buffer, 40)) throw std::runtime_error("GUID");
    return buffer;
}
static std::wstring ExePath() {
    wchar_t buffer[32768]{};
    DWORD n = GetModuleFileNameW(nullptr, buffer, 32768);
    if (!n || n >= 32768) throw std::runtime_error("EXE path");
    return std::wstring(buffer, n);
}
static void Check(bool success) {
    if (!success) throw std::runtime_error("Probe assertion failed");
}
static void SetProperty(IPropertyStore* store, REFPROPERTYKEY key, PCWSTR value) {
    PROPVARIANT pv{};
    winrt::check_hresult(InitPropVariantFromString(value, &pv));
    HRESULT hr = store->SetValue(key, pv);
    PropVariantClear(&pv);
    winrt::check_hresult(hr);
}
static void SetClsid(IPropertyStore* store, const GUID& id) {
    PROPVARIANT pv{};
    winrt::check_hresult(InitPropVariantFromCLSID(id, &pv));
    HRESULT hr = store->SetValue(PKEY_AppUserModel_ToastActivatorCLSID, pv);
    PropVariantClear(&pv);
    winrt::check_hresult(hr);
}
struct Registration {
    std::wstring app, shortcut, key;
    DWORD cookie = 0;
    bool ownKey = false, ownShortcut = false, shown = false;
    ~Registration() {
        if (shown) try { ToastNotificationManager::History().Clear(app); } catch (...) {}
        if (cookie) CoRevokeClassObject(cookie);
        if (ownShortcut && !DeleteFileW(shortcut.c_str()))
            std::wcerr << L"Remove manually: " << shortcut << L"\n";
        if (ownKey && RegDeleteTreeW(HKEY_CURRENT_USER, key.c_str()) != ERROR_SUCCESS)
            std::wcerr << L"Remove manually: HKCU\\" << key << L"\n";
    }
    void Install(const GUID& clsid, IClassFactory* factory) {
        key = L"Software\\Classes\\CLSID\\" + GuidText(clsid);
        HKEY root = nullptr;
        DWORD disposition = 0;
        LONG result = RegCreateKeyExW(HKEY_CURRENT_USER, key.c_str(), 0, nullptr, 0,
            KEY_WRITE, nullptr, &root, &disposition);
        if (result != ERROR_SUCCESS) throw std::runtime_error("Create CLSID");
        ownKey = disposition == REG_CREATED_NEW_KEY;
        if (!ownKey) { RegCloseKey(root); throw std::runtime_error("CLSID collision"); }
        std::wstring exe = ExePath();
        std::wstring command = L"\"" + exe + L"\" --activation-only";
        result = RegSetKeyValueW(root, L"LocalServer32", nullptr, REG_SZ, command.c_str(),
            static_cast<DWORD>((command.size()+1)*sizeof(wchar_t)));
        RegCloseKey(root);
        if (result != ERROR_SUCCESS) throw std::runtime_error("LocalServer32");
        winrt::check_hresult(CoRegisterClassObject(clsid, factory, CLSCTX_LOCAL_SERVER,
            REGCLS_MULTIPLEUSE, &cookie));
        PWSTR folder = nullptr;
        winrt::check_hresult(SHGetKnownFolderPath(FOLDERID_Programs, 0, nullptr, &folder));
        shortcut = std::wstring(folder) + L"\\" + app + L".lnk";
        CoTaskMemFree(folder);
        if (GetFileAttributesW(shortcut.c_str()) != INVALID_FILE_ATTRIBUTES)
            throw std::runtime_error("Shortcut collision");
        ComPtr<IShellLinkW> link;
        winrt::check_hresult(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link)));
        winrt::check_hresult(link->SetPath(exe.c_str()));
        winrt::check_hresult(link->SetArguments(L"--activation-only"));
        ComPtr<IPropertyStore> store;
        winrt::check_hresult(link.As(&store));
        SetProperty(store.Get(), PKEY_AppUserModel_ID, app.c_str());
        SetClsid(store.Get(), clsid);
        winrt::check_hresult(store->Commit());
        ComPtr<IPersistFile> persist;
        winrt::check_hresult(link.As(&persist));
        winrt::check_hresult(persist->Save(shortcut.c_str(), TRUE));
        ownShortcut = true;
        SHChangeNotify(SHCNE_CREATE, SHCNF_PATHW, shortcut.c_str(), nullptr);
        std::wcout << L"Temporary shortcut: " << shortcut << L"\nTemporary CLSID: HKCU\\" << key << std::endl;
    }
};
static void Show(ToastNotifier const& notifier, wchar_t id) {
    std::wstring token(1, id);
    std::wstring xml = L"<toast launch=\"probe:" + token +
        L"\"><visual><binding template=\"ToastGeneric\"><text>AppShelf isolated probe " + token +
        L"</text><text>Click B first, then A from Notification Center.</text></binding></visual><audio silent=\"true\"/></toast>";
    XmlDocument doc;
    doc.LoadXml(xml);
    ToastNotification toast(doc);
    toast.Tag(token);
    toast.Group(L"probe");
    notifier.Show(toast);
}
int wmain(int argc, wchar_t** argv) {
    if (argc == 2 && std::wstring(argv[1]) == L"--activation-only") return 2; // No cold-start support in this probe.
    bool interactive = argc == 2 && std::wstring(argv[1]) == L"--interactive";
    if (argc != 2 || (!interactive && std::wstring(argv[1]) != L"--self-test")) return 2;
    try {
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
        State state;
        GUID clsid{};
        winrt::check_hresult(CoCreateGuid(&clsid));
        std::wstring id = GuidText(clsid);
        state.app = L"AppShelf.ToastProbe." + id.substr(1, 36);
        auto factory = Microsoft::WRL::Make<Factory>(&state);
        Check(factory.Get() != nullptr);
        if (!interactive) {
            ComPtr<INotificationActivationCallback> callback;
            winrt::check_hresult(factory->CreateInstance(nullptr, IID_PPV_ARGS(&callback)));
            Check(callback->Activate(L"foreign", L"probe:A", nullptr, 0) == E_INVALIDARG);
            Check(callback->Activate(state.app.c_str(), L"probe:unknown", nullptr, 0) == E_INVALIDARG);
            Check(callback->Activate(state.app.c_str(), L"probe:B", nullptr, 0) == S_OK);
            Check(callback->Activate(state.app.c_str(), L"probe:B", nullptr, 0) == S_FALSE);
            Check(callback->Activate(state.app.c_str(), L"probe:A", nullptr, 0) == S_OK);
            Check(state.accepted == std::vector<std::wstring>{L"probe:B", L"probe:A"});
            std::cout << "PASS isolated COM callback: payload identity, reverse order, duplicate and invalid rejection (no Windows shell activation)\n";
        } else {
            Registration registration;
            registration.app = state.app;
            registration.Install(clsid, factory.Get());
            auto notifier = ToastNotificationManager::CreateToastNotifier(state.app);
            Check(notifier.Setting() == NotificationSetting::Enabled);
            registration.shown = true;
            Show(notifier, L'A');
            Show(notifier, L'B');
            std::wcout << L"Click B, then A in Notification Center. Timeout 120 seconds." << std::endl;
            {
                std::unique_lock<std::mutex> lock(state.mutex);
                Check(state.signal.wait_for(lock, std::chrono::seconds(120), [&] { return state.accepted.size() == 2; }));
                for (const auto& token : state.accepted) std::wcout << token << std::endl;
                Check(state.accepted == std::vector<std::wstring>{L"probe:B", L"probe:A"});
            }
            std::cout << "PASS interactive shell callback\n";
        }
        return 0;
    } catch (winrt::hresult_error const& e) {
        std::wcerr << L"FAIL " << e.message().c_str() << std::endl;
    } catch (std::exception const& e) {
        std::cerr << "FAIL " << e.what() << std::endl;
    }
    return 1;
}
