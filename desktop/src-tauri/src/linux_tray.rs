use gio::{prelude::*, BusType, Cancellable, DBusProxy, DBusProxyFlags};
use tauri::{AppHandle, Manager};

const WATCHER: &str = "org.kde.StatusNotifierWatcher";

// AppIndicator создаёт значок и без панели, на которой можно открыть его меню.
pub fn watch(app: AppHandle) {
    DBusProxy::for_bus(
        BusType::Session,
        DBusProxyFlags::DO_NOT_AUTO_START,
        None,
        WATCHER,
        "/StatusNotifierWatcher",
        WATCHER,
        Cancellable::NONE,
        move |result| {
            let Ok(proxy) = result else { return };
            let handle = app.clone();
            proxy.connect_g_properties_changed(move |watcher, _, _| {
                if !host_registered(watcher) {
                    if let Some(window) = handle.get_webview_window("main") {
                        let _ = window.show();
                    }
                }
            });
            app.manage(proxy);
        },
    );
}

pub fn available(app: &AppHandle) -> bool {
    app.try_state::<DBusProxy>()
        .is_some_and(|proxy| host_registered(&proxy))
}

fn host_registered(proxy: &DBusProxy) -> bool {
    proxy
        .cached_property("IsStatusNotifierHostRegistered")
        .and_then(|value| value.get::<bool>())
        .unwrap_or(false)
}
