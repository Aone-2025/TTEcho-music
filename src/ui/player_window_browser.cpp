#include "ttplayer/ui/player_window.h"
#include "ttplayer/core/text.h"
#include "ttplayer/ui/window_drag.h"
#include "ttplayer/ui/player_runtime_policy.h"
#include "ttplayer/ui/wtl_menu.h"
#include "ttplayer/ui/wtl_window.h"
#include "ttplayer/audio/osu_download_page.h"
#include "player_window_internal.h"
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <vector>
#include <windowsx.h>

namespace ttplayer::ui {
using namespace detail;
namespace {
bool HasBounds(const RECT& value) {
    return value.right > value.left && value.bottom > value.top;
}
}

bool PlayerWindow::BrowserAvailable() const noexcept {
    return browser_client_ && browser_client_->Available();
}
HWND PlayerWindow::MusicBrowserWindow() const noexcept {
    return browser_client_ ? browser_client_->Window() : nullptr;
}
HRESULT WINAPI PlayerWindow::BrowserSubmitCallback(void* context, const ttp_browser_track* tracks,
                                                   uint32_t count, int a, int b, int c) {
    return static_cast<PlayerWindow*>(context)->SubmitMusicBrowserTracks(tracks, count, a, b, c);
}
HRESULT WINAPI PlayerWindow::BrowserQueryCallback(void* context, uint32_t kind,
                                                  uint32_t selector, BSTR* text) {
    return static_cast<PlayerWindow*>(context)->QueryMusicBrowserInfo(kind, selector, text);
}
void WINAPI PlayerWindow::BrowserStateCallback(void* context, const ttp_browser_state* state) {
    if (state && state->size >= sizeof(*state))
        static_cast<PlayerWindow*>(context)->MusicBrowserStateChanged(*state);
}
HRESULT WINAPI PlayerWindow::BrowserSetupCallback(void* context, const wchar_t*, const wchar_t*, const wchar_t*) {
    // The page cannot choose executable URLs, command lines or a path.
    // Reuse the configured release-check/download/update workflow.
    static_cast<PlayerWindow*>(context)->CheckForUpdates(true);
    return S_OK;
}
HRESULT WINAPI PlayerWindow::BrowserAdjustWindowRectCallback(
    void* context, HWND window, uint32_t hit, RECT* bounds) {
    if (!context || !bounds) return E_POINTER;
    auto& self = *static_cast<PlayerWindow*>(context);
    if (self.browser_shutting_down_ || !window || window != self.MusicBrowserWindow())
        return RPC_E_DISCONNECTED;
    if (hit != HTCAPTION && (hit < HTLEFT || hit > HTBOTTOMRIGHT)) return E_INVALIDARG;
    const auto option = DecodePackedRuntimeOption(self.settings_.general.snap_windows, 1, 100);
    if (!option.enabled) return S_FALSE;
    std::vector<RECT> stationary;
    for (const HWND candidate : self.RegisteredDragWindows()) {
        if (candidate == window || !IsWindowVisible(candidate)) continue;
        RECT target{};
        if (GetWindowRect(candidate, &target)) stationary.push_back(target);
    }
    const RECT work = DragWorkAreaForRect(*bounds);
    if (hit == HTCAPTION) {
        // Auxiliary-window drags do not build the main window's attached group.
        const POINT correction = ComputeDragSnapCorrection({bounds, 1}, stationary, work, option.value);
        OffsetRect(bounds, correction.x, correction.y);
    } else {
        // FUN_004709A2 compares only the active edges. Unlike a move, a resize
        // does not require overlap on the other axis. The DLL clamps size last.
        const auto snap = [&](LONG coordinate, bool horizontal) {
            LONG correction{};
            int closest = option.value + 1;
            const auto consider = [&](LONG edge) {
                const LONG delta = edge - coordinate;
                if (std::abs(delta) < closest) { correction = delta; closest = std::abs(delta); }
            };
            consider(horizontal ? work.left : work.top);
            consider(horizontal ? work.right : work.bottom);
            for (const RECT& target : stationary) {
                consider(horizontal ? target.left : target.top);
                consider(horizontal ? target.right : target.bottom);
            }
            return coordinate + correction;
        };
        if (hit == HTLEFT || hit == HTTOPLEFT || hit == HTBOTTOMLEFT) bounds->left = snap(bounds->left, true);
        if (hit == HTRIGHT || hit == HTTOPRIGHT || hit == HTBOTTOMRIGHT) bounds->right = snap(bounds->right, true);
        if (hit == HTTOP || hit == HTTOPLEFT || hit == HTTOPRIGHT) bounds->top = snap(bounds->top, false);
        if (hit == HTBOTTOM || hit == HTBOTTOMLEFT || hit == HTBOTTOMRIGHT) bounds->bottom = snap(bounds->bottom, false);
    }
    return S_OK;
}
HRESULT WINAPI PlayerWindow::BrowserResolveAssociatedLyricCallback(
    void* context, const wchar_t* media_path, BSTR* output) {
    if (!output) return E_POINTER;
    *output = nullptr;
    if (!context || !media_path || !*media_path) return E_INVALIDARG;
    auto& self = *static_cast<PlayerWindow*>(context);
    if (self.browser_shutting_down_) return RPC_E_DISCONNECTED;
    if (!self.window_ || GetWindowThreadProcessId(self.window_, nullptr) != GetCurrentThreadId())
        return RPC_E_WRONG_THREAD;
    try {
        const DWORD media_attributes = GetFileAttributesW(media_path);
        if (media_attributes == INVALID_FILE_ATTRIBUTES ||
            (media_attributes & FILE_ATTRIBUTE_DIRECTORY)) return S_FALSE;
        self.EnsureLyricAssociationsLoaded();
        // Downloaded files identify the whole source (subtrack zero). Reuse
        // the exact persisted association used by LoadCurrentLyrics, including
        // the explicit NoLyric sentinel. Do not search by stem/title here.
        const auto associated = self.lyric_associations_.Find({media_path, 0});
        if (associated == std::filesystem::path(lyrics::kNoLyric)) return S_FALSE;
        std::filesystem::path lyric = associated.value_or(std::filesystem::path{});
        if (!associated) {
            const auto* playing = self.PlaybackTrackForUi();
            if (playing && !playing->subtrack && !_wcsicmp(playing->path.c_str(), media_path))
                lyric = self.associated_lyric_path_;
        }
        if (lyric.empty()) return S_FALSE;
        const DWORD attributes = GetFileAttributesW(lyric.c_str());
        if (attributes == INVALID_FILE_ATTRIBUTES || (attributes & FILE_ATTRIBUTE_DIRECTORY)) return S_FALSE;
        std::error_code error;
        lyric = std::filesystem::absolute(lyric, error).lexically_normal();
        if (error || !_wcsicmp(lyric.c_str(), media_path)) return S_FALSE;
        *output = SysAllocString(lyric.c_str());
        return *output ? S_OK : E_OUTOFMEMORY;
    } catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }
    catch (...) { return E_FAIL; }
}
HRESULT WINAPI PlayerWindow::BrowserTrackPopupMenuCallback(
    void* context, HWND owner, HMENU menu, POINT point, UINT* command) {
    if (!context || !command) return E_POINTER;
    *command = 0;
    auto& self = *static_cast<PlayerWindow*>(context);
    if (self.browser_shutting_down_ || self.close_after_skin_window_fade_ ||
        owner != self.MusicBrowserWindow() || !IsWindow(owner) || !IsMenu(menu))
        return RPC_E_DISCONNECTED;
    if (self.context_menu_open_ || !IsWindowEnabled(self.window_)) return S_OK;
    self.context_menu_open_ = true;
    struct MenuScope {
        PlayerWindow& player;
        ~MenuScope() { player.EndPopupMenuStyle(); player.context_menu_open_ = false; }
    } scope{self};
    SetForegroundWindow(owner);
    self.BeginPopupMenuStyle(menu, true);
    *command = TrackPlayerPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD,
        point.x, point.y, owner, nullptr);
    PostMessageW(owner, WM_NULL, 0, 0);
    return S_OK;
}
bool PlayerWindow::ConfigureMusicBrowser() {
    if (browser_shutting_down_ || close_after_skin_window_fade_ ||
        !BrowserAvailable() || !window_ || !IsWindow(window_)) return false;
    const auto runtime = PlayerRuntimeDirectory().wstring();
    const auto root = settings_.source_path.empty() ? PlayerRuntimeDirectory()
                                                   : settings_.source_path.parent_path();
    const auto state_file = (root / L"HttpDownloads" / L"cachelist.xml").wstring();
    // Old profiles can explicitly save an empty DownloadFolder. Restore the
    // existing native default before passing the directory to the DLL.
    if(settings_.network.download_folder.empty())
        settings_.network.download_folder=settings::NetworkSettings{}.download_folder;
    const auto downloads = settings_.network.download_folder.wstring();
    const auto cache = settings_.network.cache_folder.wstring();
    ttp_browser_config config{};
    config.size = sizeof(config);
    config.runtime_directory = runtime.c_str();
    config.state_file = state_file.c_str();
    config.download_directory = downloads.c_str();
    config.home_url = settings_.player.browser_home_url.c_str();
    config.maximum_downloads = settings_.network.max_download_tasks;
    config.artist_folders = settings_.network.create_folder_by_artist;
    config.replace_files = settings_.network.replace_file;
    config.topmost = mini_mode_ ? settings_.player.mini_top_most : settings_.player.top_most;
    config.opacity = EffectiveSkinWindowAlpha(window_);
    config.cache_directory = cache.c_str();
    config.engine = static_cast<uint32_t>(std::clamp(settings_.player.browser_engine, 0, 2));
    config.disable_gpu = settings_.player.browser_disable_gpu;
    config.accept_recommendations = settings_.network.accept_recommendation_list;
    config.initial_state.size = sizeof(config.initial_state);
    config.initial_state.bounds = settings_.player.browser_window;
    config.initial_state.alternate_bounds = settings_.player.browser_window2;
    config.initial_state.flags = (settings_.player.browser_auto_startup ? TTP_BROWSER_STATE_AUTOSTART : 0);
    const auto options = PlaybackOptionsFromSettings(settings_, PlayerRuntimeDirectory());
    if (browser_client_->Created()) return SUCCEEDED(browser_client_->Configure(config, options));
    ttp_browser_host host{};
    host.size = sizeof(host); host.version = TTP_BROWSER_ABI_VERSION;
    host.context = this; host.owner = window_; host.resources = ResourceModule();
    host.submit_tracks = BrowserSubmitCallback;
    host.query_info = BrowserQueryCallback;
    host.state_changed = BrowserStateCallback;
    host.setup_pack = BrowserSetupCallback;
    host.adjust_window_rect = BrowserAdjustWindowRectCallback;
    host.resolve_associated_lyric = BrowserResolveAssociatedLyricCallback;
    host.open_media_settings = [](void* context) -> HRESULT {auto* self=static_cast<PlayerWindow*>(context);return PostMessageW(self->window_,WM_COMMAND,kCmdMediaSourceOptions,0)?S_OK:E_FAIL;};
    static_assert(TTP_BROWSER_MENU_OPTIONS == kCmdMusicBrowserOptions);
    host.open_options = [](void* context) -> HRESULT {auto* self=static_cast<PlayerWindow*>(context);return PostMessageW(self->window_,WM_COMMAND,kCmdMusicBrowserOptions,0)?S_OK:E_FAIL;};
    host.track_popup_menu = BrowserTrackPopupMenuCallback;
    host.get_download_page=[](void*,BSTR* name,BSTR* url)->HRESULT{return AvailableOsuDownloadPage(name,url);};
    host.recognize_page_download=[](void*,const wchar_t* page,const wchar_t* url,BSTR* filename)->HRESULT{return RecognizeAvailableOsuDownload(page,url,filename);};
    host.get_page_script=[](void*,BSTR* script)->HRESULT{
        if(!script)return E_POINTER;*script=nullptr;return osu_executable_kinds.load()?audio::GetOsuPageScript(script):S_FALSE;};
    host.recognize_page_audio=[](void*,const wchar_t* page,const wchar_t* url)->HRESULT{
        return osu_executable_kinds.load()?audio::RecognizeOsuPageAudio(page,url):S_FALSE;};
    host.set_window_visible = [](void* context, HWND target, BOOL visible) -> HRESULT {
        auto* self = static_cast<PlayerWindow*>(context);
        if (target != self->MusicBrowserWindow() || !IsWindow(target) ||
            self->browser_shutting_down_ || self->close_after_skin_window_fade_)
            return RPC_E_DISCONNECTED;
        self->SetSkinWindowVisible(target, visible != FALSE);
        return S_OK;
    };
    browser_state_applying_ = true;
    const HRESULT result = browser_client_->Create(host, config, options);
    browser_state_applying_ = false;
    if (FAILED(result)) return false;
    UpdateMusicBrowserSkin();
    ApplyPlaylistToolbarLock();
    return true;
}

void PlayerWindow::UpdateMusicBrowserSkin(bool restore_bounds) {
    if (!BrowserAvailable() || !browser_client_->Created()) return;
    ttp_browser_skin snapshot{}; snapshot.size = sizeof(snapshot);
    if (skin_) {
        const auto& source = skin_->Browser();
        snapshot.valid = source.valid;
        snapshot.position = source.position;
        snapshot.content = source.content;
        snapshot.background = source.background.image;
        snapshot.background_size = source.background.size;
        snapshot.transparent_color = source.transparent_color;
        snapshot.resize_rect = source.resize_rect;
        snapshot.resize_tile = source.resize_tile;
        const skin::SkinElement* fields[] = {&source.close, &source.music, &source.downloads,
            &source.back, &source.forward, &source.refresh, &source.startup, &source.link};
        for (size_t index = 0; index < std::size(fields); ++index) {
            const auto& element = *fields[index];
            auto& control = snapshot.controls[index];
            control.bounds = element.bounds; control.image = element.image;
            control.image_size = element.image_size; control.frames = element.frames;
            control.color = element.color;
            if (!element.font.empty()) {
                control.font.lfHeight = element.font_size;
                control.font.lfWeight = FW_NORMAL;
                control.font.lfCharSet = DEFAULT_CHARSET;
                wcsncpy_s(control.font.lfFaceName, element.font.c_str(), _TRUNCATE);
            }
            if (index == TTP_BROWSER_STARTUP) control.checkbox_interval = source.checkbox_interval;
        }
    }
    browser_state_applying_ = true;
    browser_client_->SetSkin(snapshot);
    browser_state_applying_ = false;
    if (restore_bounds) ApplyMusicBrowserState();
}
void PlayerWindow::ApplyMusicBrowserState() {
    if (!BrowserAvailable()) {
        if (mini_mode_) {
            if (music_window_) ShowWindow(music_window_, SW_HIDE);
            return;
        }
        if (settings_.player.browser_visible) ShowMusicWindow(true);
        return;
    }
    if (!browser_client_->Created()) return;
    browser_state_applying_ = true;
    ttp_browser_state current{};
    static_cast<void>(browser_client_->State(current));
    browser_client_->Show(!mini_mode_ && settings_.player.browser_visible
        ? ((current.flags & TTP_BROWSER_STATE_DOWNLOADS) ? TTP_BROWSER_VIEW_DOWNLOADS : TTP_BROWSER_VIEW_MUSIC)
        : TTP_BROWSER_VIEW_HIDE);
    if (const HWND window = MusicBrowserWindow(); window && HasBounds(settings_.player.browser_window)) {
        const auto& bounds = settings_.player.browser_window;
        SetWindowPos(window, nullptr, bounds.left, bounds.top,
            bounds.right - bounds.left, bounds.bottom - bounds.top, SWP_NOACTIVATE | SWP_NOZORDER);
    }
    browser_state_applying_ = false;
}
void PlayerWindow::ShowMusicBrowser(uint32_t view) {
    if (!BrowserAvailable()) {
        if (!window_ || !skin_) return;
        if (mini_mode_ && view != TTP_BROWSER_VIEW_HIDE) return;
        if (view == TTP_BROWSER_VIEW_HIDE) ShowMusicWindow(false);
        else if (view == TTP_BROWSER_VIEW_TOGGLE) TogglePlaylistWindow();
        else ShowMusicWindow(true);
        return;
    }
    if (!ConfigureMusicBrowser()) return;
    if (mini_mode_ && view != TTP_BROWSER_VIEW_HIDE) return;
    const bool first_window = !MusicBrowserWindow();
    const RECT saved = settings_.player.browser_window;
    browser_client_->Show(view);
    if (first_window && MusicBrowserWindow() && HasBounds(saved)) {
        SetWindowPos(MusicBrowserWindow(), nullptr, saved.left, saved.top,
            saved.right - saved.left, saved.bottom - saved.top, SWP_NOACTIVATE | SWP_NOZORDER);
    }
    CaptureMusicBrowserState();
    ApplySkinWindowTopMost();
    if (!skin_window_fade_ || (!skin_window_fade_->group &&
        skin_window_fade_->target != MusicBrowserWindow()))
        ApplySkinWindowAlpha(MusicBrowserWindow(), EffectiveSkinWindowAlpha(window_));
    ApplyWindowShadow();
    if (window_) InvalidateRect(window_, nullptr, FALSE);
}
void PlayerWindow::MusicBrowserStateChanged(const ttp_browser_state& state) {
    if (browser_state_applying_) return;
    if (HasBounds(state.bounds)) settings_.player.browser_window = state.bounds;
    if (HasBounds(state.alternate_bounds)) settings_.player.browser_window2 = state.alternate_bounds;
    // Entering mini mode temporarily hides this surface; its normal-mode
    // preference must survive that transient owner/window visibility change.
    if (!mini_mode_) settings_.player.browser_visible = (state.flags & TTP_BROWSER_STATE_VISIBLE) != 0;
    settings_.player.browser_auto_startup = (state.flags & TTP_BROWSER_STATE_AUTOSTART) != 0;
    if (window_) InvalidateRect(window_, nullptr, FALSE);
}
void PlayerWindow::CaptureMusicBrowserState() {
    if (!BrowserAvailable()) { CaptureMusicWindowState(); return; }
    if (!browser_client_ || !browser_client_->Created()) return;
    ttp_browser_state state{};
    if (browser_client_->State(state)) MusicBrowserStateChanged(state);
}
bool PlayerWindow::TranslateMusicBrowserMessage(const MSG& message) const {
    if (!BrowserAvailable() || !browser_client_->Created()) return false;
    const HWND window = MusicBrowserWindow();
    if (!window || (message.hwnd != window && !IsChild(window, message.hwnd))) return false;
    if (message.message == WM_KEYDOWN || message.message == WM_SYSKEYDOWN) {
        int modifiers{};
        if (GetKeyState(VK_SHIFT) & 0x8000) modifiers |= HOTKEYF_SHIFT;
        if (GetKeyState(VK_CONTROL) & 0x8000) modifiers |= HOTKEYF_CONTROL;
        if (GetKeyState(VK_MENU) & 0x8000) modifiers |= HOTKEYF_ALT;
        for (const auto& binding : settings_.hotkey.key_map)
            if (binding.command == kCmdShowBrowser && binding.application.virtual_key == static_cast<int>(message.wParam) &&
                (binding.application.modifiers & (HOTKEYF_SHIFT | HOTKEYF_CONTROL | HOTKEYF_ALT)) == modifiers) {
                PostMessageW(window_, WM_COMMAND, kCmdShowBrowser, 0); return true;
            }
    }
    MSG copy = message;
    return browser_client_->Translate(copy);
}
HRESULT PlayerWindow::QueryMusicBrowserInfo(uint32_t kind, uint32_t selector, BSTR* output) {
    if (!output) return E_POINTER;
    *output = nullptr;
    std::wstring value;
    if (kind == 1 && selector == 1) value = L"5.7.9";
    else if (kind == 1 && selector == 2) value = L"0";
    else if (kind == 2 && (selector == 1 || selector == 2)) {
        if (skin_) value = selector == 1 ? skin_->Metadata().name : skin_->Metadata().author;
    } else return E_INVALIDARG;
    *output = SysAllocStringLen(value.data(), static_cast<UINT>(value.size()));
    return *output ? S_OK : E_OUTOFMEMORY;
}
HRESULT PlayerWindow::SubmitMusicBrowserTracks(const ttp_browser_track* items, uint32_t count,
                                              int mode0, int mode1, int mode2) {
    if ((!items && count) || count > 65535) return E_INVALIDARG;
    if (!count) return S_FALSE;
    std::vector<playlist::Track> tracks; tracks.reserve(count);
    for (uint32_t index = 0; index < count; ++index) {
        const auto& item = items[index];
        if (!item.source || !*item.source) return E_INVALIDARG;
        playlist::Track track; track.path = item.source;
        if (item.artist) track.artist = core::WideToUtf8(item.artist);
        if (item.title) track.title = core::WideToUtf8(item.title);
        if (!track.artist.empty()) track.metadata.emplace_back("Artist", track.artist);
        if (!track.title.empty()) track.metadata.emplace_back("Title", track.title);
        if (item.tid && *item.tid) track.metadata.emplace_back("TTPlayer.Tid", core::WideToUtf8(item.tid));
        tracks.push_back(std::move(track));
    }
    size_t target = playlists_.ActiveIndex();
    if (mode0) {
        const auto selected = ChooseMusicBrowserPlaylist();
        if (!selected) return HRESULT_FROM_WIN32(ERROR_CANCELLED);
        target = *selected;
    }
    if (target >= playlists_.Size()) return E_UNEXPECTED;
    if (playlists_.IsExternal(target)) return E_FAIL;
    // A single Play is an activation, whereas Add and album/batch submissions
    // retain their insertion semantics. Match the complete source (including
    // account/query and case), never a display title or service-local tid.
    if (mode2 && tracks.size() == 1) {
        const auto& requested = tracks.front();
        const auto same_source = [&](const playlist::Track& track) {
            return track.path.native() == requested.path.native() &&
                track.subtrack == requested.subtrack;
        };
        const auto& destination = playlists_.At(target).Tracks();
        const bool current_matches = !media_library_playback_active_ &&
            playing_playlist_index_ == target && current_ &&
            *current_ < destination.size() && same_source(destination[*current_]);
        const auto found = std::find_if(destination.begin(), destination.end(), same_source);
        if (current_matches || found != destination.end()) {
            const size_t row = current_matches ? *current_ :
                static_cast<size_t>(found - destination.begin());
            if (lyric_save_in_progress_ || file_info_write_in_progress_)
                return HRESULT_FROM_WIN32(ERROR_BUSY);
            // Preserve the decoder, lyrics and position when this very item is
            // already opening/playing, or waiting for the outgoing wave fade.
            // Stop clears playback_source_open_ before its fade completes.
            const bool pending = current_matches && pending_wave_track_change_ &&
                same_source(*pending_wave_track_change_);
            const bool opened = current_matches && opened_track_ &&
                same_source(*opened_track_) &&
                (network_open_pending_ || playback_source_open_);
            const auto state = audio_->State();
            if (pending || (opened && (state == audio::PlaybackState::opening ||
                state == audio::PlaybackState::playing || state == audio::PlaybackState::paused))) {
                if (target == playlists_.ActiveIndex()) {
                    playlist_selection_ = playlist_selection_anchor_ = row;
                    playlist_selected_rows_.clear();
                    playlist_selected_rows_.insert(row);
                    RememberPlaylistRow(target, row);
                    EnsurePlaylistSelectionVisible();
                    RefreshPlaylist();
                }
                if (!pending && state == audio::PlaybackState::paused) audio_->Resume();
                RefreshPlaybackUi();
                return S_OK;
            }
            SelectTrackFrom(target, row, false);
            PlayCurrent();
            return S_OK;
        }
    }
    // mode1 zero supplies the current insertion context; nonzero supplies
    // the native null context, which appends to the destination list.
    size_t insertion = playlists_.At(target).Tracks().size();
    if (!mode1 && target == playlists_.ActiveIndex() && playlist_selection_)
        insertion = std::min(insertion, *playlist_selection_ + 1);
    return CommitImportedTracks(std::move(tracks), target, insertion, false,
        mode2 ? ImportPlayback::force : ImportPlayback::none) ? S_OK : E_FAIL;
}

// ---------------------------------------------------------------------------
// Native "Music" window.  The optional ttpbrowser.dll is not shipped, so the
// music surface is a plain top-level popup painted with the lyric-window skin
// (the same frame/appearance/background/font as TTPlayerRebuild's lyric window)
// and hosting the EchoMusic backend's WebView2 form through a child window.
// ---------------------------------------------------------------------------

LRESULT CALLBACK PlayerWindow::MusicHostProc(HWND window, UINT message,
        WPARAM wparam, LPARAM lparam) {
    return DefWindowProcW(window, message, wparam, lparam);
}

LRESULT CALLBACK PlayerWindow::MusicWindowProc(HWND window, UINT message,
        WPARAM wparam, LPARAM lparam) {
    return WindowBinding<PlayerWindow>::Start(window, message, wparam, lparam,
        &PlayerWindow::music_window_,
        [](PlayerWindow* self, HWND window, UINT message, WPARAM wp, LPARAM lp) -> LRESULT {
            (void)window;
            return self->HandleMusicMessage(message, wp, lp);
        });
}

void PlayerWindow::EnsureMusicBackend() {
    static bool launched = false;
    if (launched) return;
    launched = true;
    const auto directory = PlayerRuntimeDirectory() / L"Music";
    const auto executable = directory / L"EchoBackend.exe";
    std::error_code error;
    if (!std::filesystem::exists(executable, error) || error) return;
    std::wstring command = L"\"" + executable.wstring() + L"\"";
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process{};
    if (CreateProcessW(executable.c_str(), command.data(), nullptr, nullptr, FALSE,
            CREATE_NEW_PROCESS_GROUP, nullptr, directory.c_str(), &startup, &process)) {
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
    }
}

bool PlayerWindow::CreatePlaylistMusicHost() {
    if (!playlist_window_ || !IsWindow(playlist_window_)) return false;
    if (playlist_music_host_ && IsWindow(playlist_music_host_)) return true;
    const auto directory = PlayerRuntimeDirectory() / L"Music";
    const auto executable = directory / L"EchoBackend.exe";
    std::error_code error;
    if (!std::filesystem::exists(executable, error) || error) return false;
    EnsureMusicBackend();
    // Marker child only; it stays hidden and merely supplies the screen
    // rectangle where EchoBackend reparents its WebView2 form.  Keeping the
    // parent's own paint visible until the backend attaches avoids a blank
    // hole if the helper process fails to start.
    playlist_music_host_ = CreateWindowExW(0, kMusicHostClass, nullptr,
        WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
        0, 0, 1, 1, playlist_window_, nullptr, instance_, nullptr);
    if (!playlist_music_host_) return false;
    LayoutPlaylistMusicHost();
    // Native lists were created (and shown) before the host existed.  Lay
    // them out again so the music-surface branch hides them immediately.
    LayoutPlaylistListControls();
    return true;
}

void PlayerWindow::LayoutPlaylistMusicHost() {
    if (!playlist_window_ || !playlist_music_host_ ||
        !IsWindow(playlist_music_host_) || !skin_ ||
        !skin_->Playlist().valid) return;
    // The page lives in the helper process, so every SetWindowPos on it waits
    // for that process to re-layout WebView2.  While the user drags the frame
    // border that turns each WM_SIZE into a round trip and the sizing becomes
    // stop-and-go.  Leave the page at its current rect during the live drag
    // and place it once the drag ends.
    if (dragging_skin_background_ && skin_drag_window_ == playlist_window_)
        return;
    RECT client{};
    GetClientRect(playlist_window_, &client);
    if (client.right <= 0 || client.bottom <= 0) return;
    const auto metrics = MakePlaylistGeometry(skin_->Playlist(),
        settings_.playlist.split_on_lists, client.right, client.bottom,
        VisiblePlaylistTrackCount(), PlaylistRowHeight(), playlists_.Size(),
        settings_.playlist.library_mode);
    // The page fills the skin's content opening.  When the skin keeps its
    // native toolbar outside that opening the strip is dropped and the page
    // grows over it as well.
    RECT area = PlaylistMusicSurfaceBounds(metrics);
    area.left = std::clamp<LONG>(area.left, 0, client.right);
    area.top = std::clamp<LONG>(area.top, 0, client.bottom);
    area.right = std::clamp<LONG>(area.right, area.left, client.right);
    area.bottom = std::clamp<LONG>(area.bottom, area.top, client.bottom);
    if (area.right <= area.left || area.bottom <= area.top) {
        ShowWindow(playlist_music_host_, SW_HIDE);
        return;
    }
    SetWindowPos(playlist_music_host_, HWND_TOP, area.left, area.top,
        area.right - area.left, area.bottom - area.top, SWP_NOACTIVATE);
}

bool PlayerWindow::CreateMusicWindow() {
    if (music_window_) return true;
    if (!window_ || !skin_) return false;
    const auto& layout = skin_->Lyric();
    RECT player{};
    GetWindowRect(window_, &player);
    int x = player.left + layout.position.left;
    int y = player.top + layout.position.top;
    int width = std::max<int>(360, layout.background.size.cx);
    int height = std::max<int>(280, layout.background.size.cy);
    const RECT saved = settings_.player.browser_window;
    if (saved.right > saved.left && saved.bottom > saved.top) {
        x = saved.left;
        y = saved.top;
        width = std::max<int>(width, saved.right - saved.left);
        height = std::max<int>(height, saved.bottom - saved.top);
    }
    const DWORD extended = WS_EX_TOOLWINDOW |
        (settings_.player.top_most ? WS_EX_TOPMOST : 0);
    music_window_ = CreateWindowExW(extended, kMusicWindowClass, L"Music",
        WS_POPUP | WS_CLIPSIBLINGS, x, y, width, height,
        window_, nullptr, instance_, this);
    if (!music_window_) return false;
    music_host_ = CreateWindowExW(0, kMusicHostClass, nullptr,
        WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
        0, 0, width, height, music_window_, nullptr, instance_, nullptr);
    LayoutMusicHost();
    UpdateMusicWindowRegion();
    ApplySkinWindowTopMost();
    return true;
}

void PlayerWindow::LayoutMusicHost() {
    if (!music_window_ || !music_host_) return;
    RECT client{};
    GetClientRect(music_window_, &client);
    int left = 0, top = 0, right = 0, bottom = 0;
    if (skin_ && skin_->Lyric().valid) {
        const auto& layout = skin_->Lyric();
        // The lyric frame already reserves an interior for its own text.  The
        // hosted Music content belongs in exactly that opening: using it keeps
        // the WebView2 form clear of the skin's bevel/glow so the frame is
        // never covered.  Fall back to the resize borders for skins that do
        // not declare a lyric rect.
        const RECT content = layout.lyric_bounds;
        if (content.right > content.left && content.bottom > content.top) {
            left = std::clamp<int>(content.left, 0, client.right - 1);
            top = std::clamp<int>(content.top, 0, client.bottom - 1);
            right = std::clamp<int>(layout.background.size.cx - content.right,
                                    0, client.right - 1);
            bottom = std::clamp<int>(layout.background.size.cy - content.bottom,
                                     0, client.bottom - 1);
        } else if (layout.resize_rect.right > layout.resize_rect.left &&
                   layout.resize_rect.bottom > layout.resize_rect.top) {
            left = std::clamp<int>(layout.resize_rect.left, 0, client.right - 1);
            top = std::clamp<int>(layout.resize_rect.top, 0, client.bottom - 1);
            right = std::clamp<int>(layout.background.size.cx - layout.resize_rect.right,
                                    0, client.right - 1);
            bottom = std::clamp<int>(layout.background.size.cy - layout.resize_rect.bottom,
                                     0, client.bottom - 1);
        }
    }
    if (left + right >= client.right) left = right = 0;
    if (top + bottom >= client.bottom) top = bottom = 0;
    SetWindowPos(music_host_, nullptr, left, top,
        std::max<int>(1, client.right - left - right),
        std::max<int>(1, client.bottom - top - bottom),
        SWP_NOZORDER | SWP_NOACTIVATE);
}

void PlayerWindow::UpdateMusicWindowRegion() {
    if (!music_window_ || !skin_) return;
    RECT client{};
    GetClientRect(music_window_, &client);
    if (client.right <= 0 || client.bottom <= 0) return;
    const auto& layout = skin_->Lyric();
    const auto& frame = layout.music_background.image ? layout.music_background
                                                      : layout.background;
    ApplySkinWindowRegion(music_window_, frame, layout.resize_rect,
        client.right, client.bottom, layout.resize_tile, skin_->TransparentColor());
}

void PlayerWindow::PaintMusicWindow(HDC dc) const {
    RECT client{};
    GetClientRect(music_window_, &client);
    const int width = client.right;
    const int height = client.bottom;
    if (width <= 0 || height <= 0) return;
    const HDC canvas = CreateCompatibleDC(dc);
    const HBITMAP buffer = CreateCompatibleBitmap(dc, width, height);
    const HGDIOBJ old_buffer = SelectObject(canvas, buffer);
    FillRect(canvas, &client, static_cast<HBRUSH>(GetStockObject(BLACK_BRUSH)));
    if (skin_ && skin_->Lyric().valid) {
        const auto& layout = skin_->Lyric();
        const auto& frame = layout.music_background.image ? layout.music_background
                                                          : layout.background;
        DrawResizableSkinBitmap(canvas, frame, layout.resize_rect,
                                width, height, layout.resize_tile);
        // The default lyric skin bakes "歌词秀" into the top-left corner.
        // Clear just that caption (leaving the frame title-less) while every
        // other pixel of the skin remains untouched; the panel's name lives in
        // the web content header instead.
        const bool default_skin = settings_.skin_file.empty() ||
            _wcsicmp(settings_.skin_file.c_str(), L"<Default_Skin>") == 0;
        RECT caption{14, 2, 58, 22};
        if (default_skin && caption.right > caption.left &&
            caption.bottom > caption.top && caption.left < width &&
            caption.top < height) {
            caption.right = std::min<LONG>(caption.right, width);
            caption.bottom = std::min<LONG>(caption.bottom, height);
            // The corner tile carries a horizontal sheen. Interpolating between
            // clean pixels on both sides of the caption keeps that gradient
            // continuous instead of leaving a flat rectangle.
            const int left_sample = std::max(0, static_cast<int>(caption.left) - 3);
            const int right_sample = std::min<int>(width - 1,
                static_cast<int>(caption.right) + 4);
            const int span = std::max(1, right_sample - left_sample);
            for (int y = caption.top; y < caption.bottom; ++y) {
                const COLORREF from = GetPixel(canvas, left_sample, y);
                const COLORREF to = GetPixel(canvas, right_sample, y);
                for (int x = caption.left; x < caption.right; ++x) {
                    const int t = std::clamp((x - left_sample) * 255 / span, 0, 255);
                    const auto blend = [t](int a, int b) {
                        return (a * (255 - t) + b * t) / 255;
                    };
                    SetPixel(canvas, x, y, RGB(
                        blend(GetRValue(from), GetRValue(to)),
                        blend(GetGValue(from), GetGValue(to)),
                        blend(GetBValue(from), GetBValue(to))));
                }
            }
        }
        // Third-party lyric frames are left exactly as their authors drew
        // them.  Their baked captions (e.g. XPower's "LrcShow", gold "LYRIC",
        // blue "歌词秀") are part of the artwork; automatically erasing them
        // smears the bevel, and a generic detector cannot tell a caption from
        // decorative panels/jewels.  Leaving the art untouched guarantees no
        // visible patch marks on any skin.  The window is named "Music" in the
        // web content header instead.
    }
    BitBlt(dc, 0, 0, width, height, canvas, 0, 0, SRCCOPY);
    SelectObject(canvas, old_buffer);
    DeleteObject(buffer);
    DeleteDC(canvas);
}

unsigned int PlayerWindow::MusicDragHitTest(POINT point) const {
    if (!music_window_ || !skin_ || !skin_->Lyric().valid) return kDragMove;
    const RECT resize = skin_->Lyric().resize_rect;
    if (resize.right <= resize.left || resize.bottom <= resize.top) return kDragMove;
    RECT client{};
    GetClientRect(music_window_, &client);
    const int horizontal = std::max(1, std::min(4, GetSystemMetrics(SM_CXFRAME)));
    const int vertical = std::max(1, std::min(4, GetSystemMetrics(SM_CYFRAME)));
    unsigned int hit{};
    if (point.x >= client.right - horizontal) hit |= kDragRight;
    else if (point.x <= client.left + horizontal) hit |= kDragLeft;
    if (point.y >= client.bottom - vertical) hit |= kDragBottom;
    else if (point.y <= client.top + vertical) hit |= kDragTop;
    if ((hit & (kDragLeft | kDragRight)) == 0 &&
        (hit & (kDragTop | kDragBottom)) != 0) {
        if (point.x >= client.right - horizontal * 2) hit |= kDragRight;
        else if (point.x <= client.left + horizontal * 2) hit |= kDragLeft;
    } else if ((hit & (kDragLeft | kDragRight)) != 0 &&
               (hit & (kDragTop | kDragBottom)) == 0) {
        if (point.y >= client.bottom - vertical * 2) hit |= kDragBottom;
        else if (point.y <= client.top + vertical * 2) hit |= kDragTop;
    }
    return hit == 0 ? kDragMove : hit;
}

void PlayerWindow::CaptureMusicWindowState() {
    if (!music_window_ || !IsWindow(music_window_)) return;
    RECT bounds{};
    if (GetWindowRect(music_window_, &bounds) &&
        bounds.right > bounds.left && bounds.bottom > bounds.top) {
        settings_.player.browser_window = bounds;
    }
}

void PlayerWindow::ShowMusicWindow(bool visible) {
    if (!window_) return;
    if (visible) {
        EnsureMusicBackend();
        if (!playlist_window_ && !CreatePlaylistWindow()) {
            // No playlist surface in this package: retain the legacy
            // standalone Music frame so the network page still has a dock.
            if (!music_window_ && !CreateMusicWindow()) return;
            const RECT saved = settings_.player.browser_window;
            if (!IsWindowVisible(music_window_) && saved.right > saved.left &&
                saved.bottom > saved.top) {
                SetWindowPos(music_window_, nullptr, saved.left, saved.top,
                    saved.right - saved.left, saved.bottom - saved.top,
                    SWP_NOZORDER | SWP_NOACTIVATE);
            }
            LayoutMusicHost();
            UpdateMusicWindowRegion();
            ShowWindow(music_window_, SW_SHOWNOACTIVATE);
            ApplySkinWindowTopMost();
            ApplyWindowShadow();
            settings_.player.browser_visible = true;
            InvalidateRect(music_window_, nullptr, TRUE);
            UpdateWindow(music_window_);
            return;
        }
        CreatePlaylistMusicHost();
        LayoutPlaylistMusicHost();
        settings_.player.playlist_visible = true;
        settings_.player.browser_visible = true;
        SetSkinWindowVisible(playlist_window_, true);
    } else {
        if (playlist_window_) SetSkinWindowVisible(playlist_window_, false);
        settings_.player.playlist_visible = false;
        settings_.player.browser_visible = false;
    }
    if (window_) InvalidateRect(window_, nullptr, FALSE);
}

void PlayerWindow::ToggleMusicWindow() {
    // The network surface now lives inside the playlist popup; a standalone
    // Music frame is only used when the skin has no playlist at all.
    if (playlist_window_ || CreatePlaylistWindow()) {
        TogglePlaylistWindow();
        return;
    }
    const bool visible = music_window_ && IsWindow(music_window_) &&
                         IsWindowVisible(music_window_);
    ShowMusicWindow(!visible);
}

LRESULT PlayerWindow::HandleMusicMessage(UINT message, WPARAM wparam,
                                         LPARAM lparam) {
    switch (message) {
    case WM_ERASEBKGND:
        if (wparam) PaintMusicWindow(reinterpret_cast<HDC>(wparam));
        return 1;
    case WM_PRINTCLIENT:
        if (wparam && (lparam & PRF_CLIENT) != 0)
            PaintMusicWindow(reinterpret_cast<HDC>(wparam));
        return 0;
    case WM_GETMINMAXINFO: {
        auto* limits = reinterpret_cast<MINMAXINFO*>(lparam);
        if (!limits || !skin_) return 0;
        const auto& layout = skin_->Lyric();
        limits->ptMinTrackSize = {
            std::max<LONG>(360, layout.background.size.cx),
            std::max<LONG>(280, layout.background.size.cy)};
        RECT work{};
        SystemParametersInfoW(SPI_GETWORKAREA, 0, &work, 0);
        limits->ptMaxTrackSize = {work.right - work.left, work.bottom - work.top};
        return 0;
    }
    case WM_SIZE:
        LayoutMusicHost();
        UpdateMusicWindowRegion();
        InvalidateRect(music_window_, nullptr, FALSE);
        return 0;
    case WM_PAINT: {
        PAINTSTRUCT paint{};
        const HDC dc = BeginPaint(music_window_, &paint);
        PaintMusicWindow(dc);
        EndPaint(music_window_, &paint);
        return 0;
    }
    case WM_CLOSE:
        ShowMusicWindow(false);
        return 0;
    case WM_NCHITTEST:
        return HTCLIENT;
    case WM_SETCURSOR: {
        if (reinterpret_cast<HWND>(wparam) != music_window_) return FALSE;
        if (LOWORD(lparam) != HTCLIENT) break;
        POINT point{};
        GetCursorPos(&point);
        ScreenToClient(music_window_, &point);
        const unsigned int hit = MusicDragHitTest(point);
        if (hit != kDragMove) {
            LPCWSTR cursor = IDC_ARROW;
            if (hit == (kDragRight | kDragBottom) ||
                hit == (kDragLeft | kDragTop)) cursor = IDC_SIZENWSE;
            else if (hit == (kDragLeft | kDragBottom) ||
                     hit == (kDragRight | kDragTop)) cursor = IDC_SIZENESW;
            else if ((hit & (kDragLeft | kDragRight)) != 0) cursor = IDC_SIZEWE;
            else cursor = IDC_SIZENS;
            SetCursor(LoadCursorW(nullptr, cursor));
            return TRUE;
        }
        break;
    }
    case WM_MOUSEMOVE: {
        const POINT point{GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
        if (dragging_skin_background_ && skin_drag_window_ == music_window_ &&
            GetCapture() == music_window_) {
            ContinueSkinBackgroundDrag(music_window_, point);
            return 0;
        }
        break;
    }
    case WM_LBUTTONDOWN: {
        const POINT point{GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
        SIZE minimum{};
        if (skin_ && skin_->Lyric().valid) {
            minimum = skin_->Lyric().background.size;
            minimum.cx = std::max<LONG>(360, minimum.cx);
            minimum.cy = std::max<LONG>(280, minimum.cy);
        }
        BeginSkinBackgroundDrag(music_window_, point, MusicDragHitTest(point), minimum);
        return 0;
    }
    case WM_LBUTTONUP:
        if (dragging_skin_background_ && skin_drag_window_ == music_window_)
            EndSkinMouseCapture();
        return 0;
    case WM_CAPTURECHANGED:
    case WM_CANCELMODE:
        if (skin_drag_window_ == music_window_) EndSkinMouseCapture();
        return 0;
    case WM_CONTEXTMENU: {
        POINT point{GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
        if (point.x == -1 && point.y == -1) {
            RECT bounds{};
            GetWindowRect(music_window_, &bounds);
            point = {(bounds.left + bounds.right) / 2,
                     (bounds.top + bounds.bottom) / 2};
        }
        ShowContextMenu(point, music_window_);
        return 0;
    }
    case WM_MOVE:
    case WM_EXITSIZEMOVE:
        CaptureMusicWindowState();
        return 0;
    case WM_DESTROY:
        if (skin_drag_window_ == music_window_) EndSkinMouseCapture();
        music_host_ = nullptr;
        music_window_ = nullptr;
        if (window_) InvalidateRect(window_, nullptr, FALSE);
        return 0;
    }
    return DefWindowProcW(music_window_, message, wparam, lparam);
}
} // namespace ttplayer::ui
