#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use tauri::{
    menu::{Menu, MenuItem},
    tray::TrayIconBuilder,
    Manager, WindowEvent,
};

#[cfg(target_os = "linux")]
mod linux_tray;

fn main() {
    tauri::Builder::default()
        .setup(|app| {
            let open = MenuItem::with_id(app, "open", "Открыть MusX", true, None::<&str>)?;
            let quit = MenuItem::with_id(app, "quit", "Выйти", true, None::<&str>)?;
            let menu = Menu::with_items(app, &[&open, &quit])?;

            if let Err(error) = TrayIconBuilder::with_id("player")
                .icon(tauri::include_image!("icons/32x32.png"))
                .tooltip("MusX")
                .menu(&menu)
                .show_menu_on_left_click(true)
                .on_menu_event(|app, event| match event.id.as_ref() {
                    "open" => {
                        if let Some(window) = app.get_webview_window("main") {
                            let _ = window.show();
                            let _ = window.unminimize();
                            let _ = window.set_focus();
                        }
                    }
                    "quit" => app.exit(0),
                    _ => {}
                })
                .build(app)
            {
                eprintln!("Не удалось создать значок MusX в трее: {error}");
                return Ok(());
            }

            #[cfg(target_os = "linux")]
            linux_tray::watch(app.handle().clone());
            Ok(())
        })
        .on_window_event(|window, event| {
            if let WindowEvent::CloseRequested { api, .. } = event {
                if window.label() != "main" || window.app_handle().tray_by_id("player").is_none() {
                    return;
                }
                #[cfg(target_os = "linux")]
                if !linux_tray::available(window.app_handle()) {
                    return;
                }
                if window.hide().is_ok() {
                    api.prevent_close();
                }
            }
        })
        .run(tauri::generate_context!())
        .expect("failed to run MusX desktop");
}
