#define NOMINMAX
#include <windows.h>
#include <wrl.h>
#include <string>
#include <string_view>
#include <shlobj.h>
#include <WebView2.h>

using namespace Microsoft::WRL;
using namespace std::literals;
static HWND host{};
static ComPtr<ICoreWebView2Controller> controller;
static ComPtr<ICoreWebView2> page;
static int result = 1;

constexpr auto oauth = L"https://user.48.cn/Oauth2/authorize?client_id=2020060301358&response_type=code";
// No host object, injected native method, arbitrary navigation or persistent cookies.
constexpr auto bridge = LR"js(
(() => {
 if (window !== top || !['https://user.48.cn','https://h5.48.cn'].includes(location.origin)) return;
 window._dsbridge = {call(method,args) {
   if (method === 'snhSiguaLoginParams') {
     try {
       const doc = JSON.parse(args);
       const code = (doc?.data || doc)?.code;
       if (typeof code === 'string' && code.trim().length > 0 && code.length <= 1024)
         window.chrome.webview.postMessage(code.trim());
     } catch {}
   }
   return '{"data":null}';
 }};
})();
)js";
static bool trusted(LPCWSTR url) {
    if (!url) return false;
    std::wstring_view s(url);
    return s.starts_with(L"https://user.48.cn/"sv) || s.starts_with(L"https://h5.48.cn/"sv);
}
static HRESULT finish(int status) {
    result = status;
    PostMessage(host, WM_CLOSE, 0, 0);
    return S_OK;
}
static LRESULT CALLBACK proc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    switch (msg) {
        case WM_SIZE:
            if (controller) { RECT r{}; GetClientRect(h,&r); controller->put_Bounds(r); }
            break;
        case WM_SETFOCUS:
            if (controller) controller->MoveFocus(COREWEBVIEW2_MOVE_FOCUS_REASON_PROGRAMMATIC);
            break;
        case WM_DPICHANGED: {
            const auto r = reinterpret_cast<RECT*>(lp);
            SetWindowPos(h, nullptr, r->left, r->top, r->right-r->left, r->bottom-r->top, SWP_NOZORDER|SWP_NOACTIVATE);
            return 0;
        }
        case WM_TIMER: return finish(3);
        case WM_DESTROY:
            PostQuitMessage(0);
            return 0;
    }
    return DefWindowProc(h,msg,wp,lp);
}
static HRESULT ready(HRESULT error, ICoreWebView2Controller* ctl) {
    if (FAILED(error) || !ctl) return finish(2);
    controller = ctl;
    if (FAILED(ctl->get_CoreWebView2(&page)) || !page) return finish(2);
    RECT r{}; GetClientRect(host,&r);
    ctl->put_Bounds(r);
    ctl->put_IsVisible(TRUE);
    ComPtr<ICoreWebView2Settings> settings;
    if (FAILED(page->get_Settings(&settings)) || !settings ||
        FAILED(settings->put_AreHostObjectsAllowed(FALSE)) ||
        FAILED(settings->put_AreDevToolsEnabled(FALSE)) ||
        FAILED(settings->put_AreDefaultContextMenusEnabled(FALSE))) return finish(2);
    ComPtr<ICoreWebView2Settings3> settings3;
    if (SUCCEEDED(settings.As(&settings3))) settings3->put_AreBrowserAcceleratorKeysEnabled(FALSE);
    ComPtr<ICoreWebView2Settings4> settings4;
    if (SUCCEEDED(settings.As(&settings4))) {
        settings4->put_IsPasswordAutosaveEnabled(FALSE);
        settings4->put_IsGeneralAutofillEnabled(FALSE);
    }
    EventRegistrationToken token{};
    if (FAILED(page->add_NavigationStarting(Callback<ICoreWebView2NavigationStartingEventHandler>(
        [](auto*, ICoreWebView2NavigationStartingEventArgs* args) {
            LPWSTR url{}; args->get_Uri(&url);
            bool allowed = trusted(url); CoTaskMemFree(url);
            return args->put_Cancel(!allowed);
        }).Get(), &token))) return finish(3);
    if (FAILED(page->add_NavigationCompleted(Callback<ICoreWebView2NavigationCompletedEventHandler>(
        [](auto*, ICoreWebView2NavigationCompletedEventArgs* args) {
            BOOL success = FALSE;
            COREWEBVIEW2_WEB_ERROR_STATUS reason{};
            args->get_IsSuccess(&success);
            args->get_WebErrorStatus(&reason);
            if (result == 1 && !success && reason != COREWEBVIEW2_WEB_ERROR_STATUS_OPERATION_CANCELED)
                return finish(3);
            return S_OK;
        }).Get(), &token))) return finish(3);
    if (FAILED(page->add_NewWindowRequested(Callback<ICoreWebView2NewWindowRequestedEventHandler>(
        [](auto*, ICoreWebView2NewWindowRequestedEventArgs* args) { return args->put_Handled(TRUE); }).Get(), &token))) return finish(3);
    if (FAILED(page->add_PermissionRequested(Callback<ICoreWebView2PermissionRequestedEventHandler>(
        [](auto*, ICoreWebView2PermissionRequestedEventArgs* args) { return args->put_State(COREWEBVIEW2_PERMISSION_STATE_DENY); }).Get(), &token))) return finish(3);
    ComPtr<ICoreWebView2_4> web4;
    if (FAILED(page.As(&web4)) || FAILED(web4->add_DownloadStarting(Callback<ICoreWebView2DownloadStartingEventHandler>(
        [](auto*, ICoreWebView2DownloadStartingEventArgs* args) { return args->put_Cancel(TRUE); }).Get(), &token))) return finish(3);
    if (FAILED(page->add_WebMessageReceived(Callback<ICoreWebView2WebMessageReceivedEventHandler>(
        [](auto*, ICoreWebView2WebMessageReceivedEventArgs* args) {
            LPWSTR sender{}, code{};
            args->get_Source(&sender);
            bool allowed = trusted(sender); CoTaskMemFree(sender);
            if (!allowed || result != 1 || FAILED(args->TryGetWebMessageAsString(&code)) || !code) return S_OK;
            auto length = wcslen(code);
            if (length > 0 && length <= 1024) {
                DWORD sent{}, bytes = static_cast<DWORD>(length*sizeof(WCHAR));
                BOOL ok = WriteFile(GetStdHandle(STD_OUTPUT_HANDLE),code,bytes,&sent,nullptr);
                finish(ok && sent == bytes ? 0 : 3);
            }
            CoTaskMemFree(code);
            return S_OK;
        }).Get(), &token))) return finish(3);
    if (FAILED(page->AddScriptToExecuteOnDocumentCreated(bridge,
        Callback<ICoreWebView2AddScriptToExecuteOnDocumentCreatedCompletedHandler>(
            [](HRESULT hr,LPCWSTR) {
                if (FAILED(hr) || FAILED(page->Navigate(oauth))) return finish(3);
                return S_OK;
            }).Get()))) return finish(3);
    return S_OK;
}
static HRESULT environment(HRESULT error, ICoreWebView2Environment* env) {
    if (FAILED(error) || !env) return finish(2);
    ComPtr<ICoreWebView2Environment10> env10;
    ComPtr<ICoreWebView2ControllerOptions> options;
    if (FAILED(env->QueryInterface(IID_PPV_ARGS(&env10))) ||
        FAILED(env10->CreateCoreWebView2ControllerOptions(&options)) ||
        FAILED(options->put_IsInPrivateModeEnabled(TRUE)) ||
        FAILED(env10->CreateCoreWebView2ControllerWithOptions(host, options.Get(),
            Callback<ICoreWebView2CreateCoreWebView2ControllerCompletedHandler>(ready).Get()))) return finish(2);
    return S_OK;
}
int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, LPWSTR arg, int) {
    if (std::wstring_view(arg) == L"--check-runtime") {
        LPWSTR version{};
        auto hr = GetAvailableCoreWebView2BrowserVersionString(nullptr, &version);
        CoTaskMemFree(version);
        return SUCCEEDED(hr) && trusted(oauth) && !trusted(L"https://user.48.cn.example.com/") ? 0 : 2;
    }
    if (std::wstring_view(arg) != L"--authorize" || GetFileType(GetStdHandle(STD_OUTPUT_HANDLE)) != FILE_TYPE_PIPE) return 1;
    SetHandleInformation(GetStdHandle(STD_OUTPUT_HANDLE), HANDLE_FLAG_INHERIT, 0);
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    if (FAILED(CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED))) return 2;
    WNDCLASS wc{}; wc.lpfnWndProc=proc; wc.hInstance=instance;
    wc.hbrBackground=GetSysColorBrush(COLOR_WINDOW); wc.hCursor=LoadCursor(nullptr, IDC_ARROW);
    wc.lpszClassName=L"Desktop48.Sigua";
    if (!RegisterClass(&wc)) return 3;
    PWSTR local{};
    if (FAILED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &local))) return 3;
    std::wstring data = std::wstring(local) + L"\\Desktop48.Avalonia\\WebView2";
    CoTaskMemFree(local);
    RECT area{}; SystemParametersInfo(SPI_GETWORKAREA,0,&area,0);
    auto dpi=GetDpiForSystem();
    int w=std::min<int>(area.right-area.left, MulDiv(485,dpi,96));
    int h=std::min<int>(area.bottom-area.top, MulDiv(650,dpi,96));
    host = CreateWindow(wc.lpszClassName,L"丝瓜账号授权  ·  user.48.cn",WS_OVERLAPPEDWINDOW,
        (area.right+area.left-w)/2, (area.bottom+area.top-h)/2, w,h,nullptr,nullptr,instance,nullptr);
    if (!host) return 3;
    ShowWindow(host, SW_SHOW); SetTimer(host,1,300000,nullptr);
    if (FAILED(CreateCoreWebView2EnvironmentWithOptions(nullptr,data.c_str(),nullptr,
        Callback<ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler>(environment).Get()))) return 2;
    MSG msg{};
    while (GetMessage(&msg,nullptr,0,0)>0) { TranslateMessage(&msg); DispatchMessage(&msg); }
    if (controller) controller->Close();
    page.Reset(); controller.Reset();
    CoUninitialize();
    return result;
}
