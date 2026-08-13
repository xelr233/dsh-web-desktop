# Changelog

All notable changes to DSH-Web Desktop are documented here.

## [1.3.2] - 2026-08-14

### Improved

- First-run setup now downloads the official DeepSeek Harness ZIP directly with visible progress; Git is no longer required for the normal path.
- Automatically extracts the source archive, installs dependencies, saves the configuration, and starts the local service.
- Falls back to a shallow Git clone when the archive download fails and Git is available.
- Guides users to install Node.js and supports retrying setup without restarting the app.
- Provides clearer manual recovery instructions when download or dependency installation fails.

## [1.3.1] - 2026-08-14

### Added

- Native Windows single-file launcher for the DeepSeek Harness Web UI.
- Animated startup screen while the local gateway becomes ready.
- First-run automatic installation and existing-checkout discovery.
- WebView2 desktop shell with external-link and download handling.
- System-tray residency with show, browser-open, and exit actions.
- Port reuse, single-instance locking, local logs, crash logging, and Job Object cleanup.
- Optional JSON configuration for port, working directory, and Node.js path.
