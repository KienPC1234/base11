# Hướng dẫn Custom Base11

> Ngôn ngữ: [English](CUSTOMIZATION.md) | **Tiếng Việt**

Tài liệu kỹ thuật hướng dẫn tùy biến Profile, Registry, Appx, Capabilities, Offline Installers, Plugin, Branding, Driver và cấu hình ISO cho **base11** (kiến trúc `.NET Framework 4.8` C#).

---

## 1. Kiến trúc kế thừa Profile

Tất cả profile nằm trong `profiles/` (profile hệ thống: `base.json`, `dev.json`, `tech.json`) và `profiles/custom/` (profile người dùng tự tạo, tự động xuất hiện trong TUI).

### Quy tắc kế thừa (`extends`)

- Mặc định mọi profile khác `base.json` đều tự động kế thừa `base.json` nếu không khai báo `extends`.
- Có thể kế thừa nhiều cấp: `base` -> `dev` -> `custom-a` -> `custom-b`.
- Đặt `"extends": "none"` để tạo profile độc lập hoàn toàn, không kế thừa `base.json`.
- Builder tự phát hiện vòng lặp kế thừa (`Circular profile inheritance`) và báo lỗi ngay ở bước đọc profile.

### Quy tắc hợp nhất & ghi đè

| Trường | Cơ chế khi profile con khai báo |
|---|---|
| `remove_appx`, `enable_features`, `disable_features`, `remove_capabilities`, `disable_services`, `disable_scheduled_tasks`, `winget_packages` | Gộp nối tiếp (loại trùng không phân biệt hoa thường). Dùng mảng `exclude_*` tương ứng để bỏ bớt mục kế thừa từ profile cha. |
| `registry_tweaks` | So khớp theo bộ khóa `(hive, path, name)`. Nếu profile con khai báo trùng khóa với cha, giá trị của **profile con ghi đè tại chỗ**. |
| `branding` | Ghi đè từng thuộc tính khác `null`/rỗng (ví dụ chỉ cần đổi `oem_model`, các ảnh nền vẫn giữ của cha). |
| `offline_installers` | So khớp theo `filename`. Nếu trùng `filename`, entry của profile con ghi đè cha. |
| `plugins` | So khớp theo `id`. Profile con có thể ghi đè cấu hình plugin cha, đặt `"enabled": false`, hoặc bỏ hẳn qua `exclude_plugins`. |

---

## 2. Tham chiếu Schema Profile JSON

| Trường | Kiểu | Mô tả |
|---|---|---|
| `name` | `string` | Tên định danh profile (dùng đặt tên file ISO đầu ra). |
| `description` | `string` | Mô tả ngắn hiển thị trong TUI. |
| `extends` | `string` | Tên profile cha (`"base"`, `"dev"`, `"tech"`), đường dẫn tới file `.json`, hoặc `"none"`. |
| `branding` | `object` | Cấu hình OEM, Dark Mode, Taskbar, Wallpaper, Lockscreen, OEM Logo. |
| `remove_appx` / `exclude_appx` | `string[]` | Chuỗi con khớp với `PackageName` của Appx provisioned (DISM `/Remove-ProvisionedAppxPackage`). |
| `enable_features` | `string[]` | Tên Optional Feature cần bật (`/Enable-Feature /All /NoRestart`), ví dụ `Microsoft-Windows-Subsystem-Linux`. |
| `disable_features` / `exclude_features` | `string[]` | Tên Optional Feature cần gỡ bỏ (`/Disable-Feature /Remove /NoRestart`), ví dụ `Recall`. |
| `remove_capabilities` / `exclude_capabilities` | `string[]` | Chuỗi con khớp với `Capability Identity` (DISM `/Remove-Capability`), ví dụ `Browser.InternetExplorer~~~~0.0.11.0`. |
| `disable_services` / `exclude_services` | `string[]` | Tên service trong `SYSTEM\ControlSet001\Services\<Name>` đặt `Start = 4` (Disabled). Chỉ sửa nếu service thực sự tồn tại trong hive. |
| `disable_scheduled_tasks` / `exclude_scheduled_tasks` | `string[]` | Đường dẫn tác vụ trong Task Scheduler cần tắt ở giai đoạn `specialize`. |
| `registry_tweaks` | `object[]` | Danh sách khóa registry áp trực tiếp vào hive offline (`DEFAULT`, `SOFTWARE`, `SYSTEM`). |
| `offline_installers` | `object[]` | Bộ cài `.msi`, `.exe`, `.msixbundle` tự tải, xác thực SHA-256 và đóng gói vào ISO. |
| `winget_packages` / `exclude_winget_packages` | `string[]` | Danh sách ID `winget` cài trực tuyến ở lần đăng nhập đầu qua `Base11AppInstaller.exe`. |
| `plugins` / `exclude_plugins` | `object[]` / `string[]` | Danh sách plugin thực thi ở giai đoạn `offline` hoặc `specialize`. |

### Ví dụ tạo Profile Custom

Tạo file `profiles/custom/workstation.json`:

```json
{
  "name": "workstation",
  "extends": "dev",
  "description": "Developer workstation: keeps Xbox Game Bar, drops Docker, adds Neovim and custom registry tweaks.",
  "branding": {
    "oem_model": "Base11 26H2 - Workstation"
  },
  "exclude_appx": [
    "Microsoft.GamingApp",
    "Microsoft.XboxGamingOverlay"
  ],
  "exclude_services": [
    "XblAuthManager",
    "XblGameSave"
  ],
  "registry_tweaks": [
    {
      "hive": "SOFTWARE",
      "path": "Policies\\Microsoft\\Windows\\GameDVR",
      "name": "AllowGameDVR",
      "type": "DWord",
      "value": 1,
      "description": "Ghi de base.json de bat lai GameDVR"
    },
    {
      "hive": "DEFAULT",
      "path": "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced",
      "name": "TaskbarAl",
      "type": "DWord",
      "value": 0,
      "description": "Can trai icon Taskbar"
    }
  ],
  "winget_packages": [
    "Neovim.Neovim",
    "Obsidian.Obsidian"
  ],
  "exclude_winget_packages": [
    "Docker.DockerDesktop"
  ]
}
```

### Quy ước `registry_tweaks`

| Thuộc tính | Giá trị hợp lệ | Ghi chú |
|---|---|---|
| `hive` | `"DEFAULT"`, `"SOFTWARE"`, `"SYSTEM"` | `DEFAULT` nạp từ `Users\Default\NTUSER.DAT` (áp cho mọi user mới). `SYSTEM` luôn dùng `ControlSet001\...` (không dùng `CurrentControlSet`). |
| `path` | Chuỗi đường dẫn key | Không thêm dấu `\` ở đầu. |
| `name` | Tên value hoặc `"(Default)"` | Dùng `"(Default)"` để đặt giá trị mặc định của key. |
| `type` | `"DWord"`, `"QWord"`, `"String"`, `"ExpandString"` | Tự tạo key nếu chưa tồn tại. |
| `value` | Số hoặc chuỗi | Giá trị cần ghi. |
| `action` | `"delete"` (tùy chọn) | Xóa value thay vì ghi (không cần `type`/`value`). |

---

## 3. Hệ thống Plugin

Base11 hỗ trợ plugin đa định dạng, có xác thực **SHA-256** trước khi chạy trong Guest OS và được cache tại `installers/plugins/<id>/` (đã nằm trong `.gitignore`).

### Các loại Plugin được hỗ trợ

| `type` | Giai đoạn (`stage`) | Cách thực thi |
|---|---|---|
| `bat` / `cmd` | `specialize` hoặc `offline` | `cmd.exe /c "<script>" <args>` (working directory là thư mục plugin). |
| `ps1` | `specialize` hoặc `offline` | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File "<script>" <args>`. |
| `reg` | `specialize` | `reg.exe import "<file.reg>"`. |
| `msi` | `specialize` | `msiexec.exe /i "<file.msi>" <args>` (mặc định `/qn /norestart`). |
| `exe` | `specialize` | Chạy trực tiếp `"<file.exe>" <args>`. |

### Hai giai đoạn thực thi (`stage`)

1. **`"stage": "specialize"` (mặc định nếu bỏ trống):**
   - Được đóng gói vào `sources\$OEM$\$1\Base11\plugins\<id>\` kèm file `checksums.sha256`.
   - `Base11Provisioner.exe` kiểm tra lại SHA-256 toàn bộ file chính và file phụ (`files`) trước khi thực thi trong quá trình cài Windows (`specialize`).
   - Ghi toàn bộ log ra `C:\Base11\setup-complete.log`.
2. **`"stage": "offline"`:**
   - Chạy ngay trên máy host ở Stage 3 khi `install.wim` đang mount.
   - Không đóng gói vào ISO.
   - Hỗ trợ biến `{MOUNT}` trong `args` và biến môi trường `BASE11_MOUNT_DIR`, `BASE11_REPO_ROOT` để thao tác trực tiếp lên ảnh offline.

### Nguồn file Plugin (Online URL hoặc Local)

- **Từ URL:** Khai báo `url` (và tùy chọn `sha256` để ghim hash). Builder tự tải về `installers/plugins/<id>/` khi chưa có.
- **Từ máy cục bộ (Local):** Đặt file vào `plugins/<id>/<filename>` (không cần `url`). Builder tự copy vào cache và tính SHA-256 khi đóng gói.

### Ví dụ Plugin tải từ GitHub + file phụ ghim SHA-256

```json
{
  "id": "remove-edge",
  "name": "Remove Microsoft Edge (preserves WebView2)",
  "enabled": true,
  "type": "bat",
  "stage": "specialize",
  "filename": "Edge.bat",
  "url": "https://raw.githubusercontent.com/ShadowWhisperer/Remove-MS-Edge/main/Batch/Edge.bat",
  "args": "-auto",
  "files": [
    {
      "filename": "setup.x64.exe",
      "url": "https://raw.githubusercontent.com/ShadowWhisperer/Remove-MS-Edge/main/_Source/setup.x64.exe",
      "sha256": "0950336e0d633eb645e0cf66780d2102a182caa184264d4f62146fe229f636e7"
    }
  ]
}
```

### Ví dụ Plugin cục bộ (`.reg` hoặc `.ps1` chạy `offline`)

```json
{
  "id": "custom-registry-pack",
  "name": "Import custom registry pack",
  "enabled": true,
  "type": "reg",
  "stage": "specialize",
  "filename": "custom.reg"
}
```

```json
{
  "id": "offline-mount-hook",
  "name": "Custom offline image hook",
  "enabled": true,
  "type": "ps1",
  "stage": "offline",
  "filename": "hook.ps1",
  "args": "-MountDir \"{MOUNT}\""
}
```

---

## 4. Thêm Offline Installers & Online Winget Packages

### Offline Installers (`offline_installers`)

- Các file `.msi` / `.exe` được tự tải vào `installers/`, kiểm tra magic header (`MZ` hoặc OLE MSI, không chấp nhận HTML lỗi), tính SHA-256 vào `checksums.sha256` và nhúng vào ISO.
- `Base11Provisioner.exe` chỉ chạy file có trong manifest `packages.json` và khớp SHA-256 100%.
- Riêng `WindowsTerminal.msixbundle` được cài thẳng vào ảnh offline qua DISM `/Add-ProvisionedAppxPackage /SkipLicense`.

```json
{
  "name": "7-Zip x64",
  "winget_id": "7zip.7zip",
  "filename": "7z-x64.msi",
  "url": "https://www.7-zip.org/a/7z2409-x64.msi",
  "args": "/qn /norestart"
}
```

### Online Winget Packages (`winget_packages`)

- Chỉ khi danh sách `winget_packages` sau cùng có ít nhất 1 mục, Builder mới biên dịch và chép `Base11AppInstaller.exe` cùng shortcut Desktop vào ISO.
- Nếu profile không có gói online (như `base.json`), ISO không kèm `Base11AppInstaller.exe` để giữ Desktop sạch hoàn toàn.

---

## 5. Tùy chỉnh Branding & Giao diện

| Thành phần | Vị trí file | Yêu cầu kỹ thuật |
|---|---|---|
| Hình nền Desktop | `assets/wallpaper.png` | PNG/JPG (khuyến nghị 4K 3840x2160). Được áp qua `templates/base11.theme`. |
| Màn hình khóa | `assets/lockscreen.png` | PNG/JPG. Áp qua policy `PersonalizationCSP` / `LockScreenImage`. |
| Logo OEM (Settings -> System -> About) | `assets/oemlogo.bmp` | BMP 24-bit, khuyến nghị 120x120 px. |
| Icon ứng dụng Builder / Guest EXE | `assets/base11.ico` | Multi-resolution ICO (`16, 32, 48, 64, 256` px), nhúng qua `/win32icon:`. |
| Theme mặc định | `templates/base11.theme` | Định dạng ASCII `.theme`, tự đổi tên file ảnh theo `wallpaper_file`. |

Trong profile JSON, có thể tắt toàn bộ branding bằng `"branding": { "enabled": false }` hoặc chỉ đổi đường dẫn ảnh trong mục `branding`.

---

## 6. Nhúng Driver & Tùy chỉnh Edition

### Nhúng Driver Offline (`drivers/`)

| Thư mục | Đích nhúng | Loại driver phù hợp |
|---|---|---|
| `drivers/boot/` | `boot.wim` (WinPE Setup) + `install.wim` | Storage controller: Intel VMD/RST, NVMe, RAID, VirtIO SCSI. |
| `drivers/install/` | Chỉ `install.wim` (Windows OS) | Wi-Fi, LAN Ethernet, Chipset, Audio, Touchpad. |

Chỉ cần giải nén bộ driver chứa file `.inf`, `.sys`, `.cat` vào thư mục con tương ứng (hỗ trợ đệ quy `/Recurse`).

### Danh sách Edition (`config/editions.json`)

File `config/editions.json` chứa danh sách Edition và Generic Retail Key của Microsoft (chỉ dùng để Windows Setup tự chọn đúng bản mà không hỏi Product Key; không kích hoạt bản quyền). Builder tự đối chiếu `name` với danh sách index thực tế trong `install.wim`/`install.esd`, không cần gán số index cứng.

---

## 7. Tài khoản Zero-OOBE & Tham số CLI

### Tùy chọn tài khoản

- **Trong TUI (Step 5):** Chọn `Standard WIM (LZX + Auto User)` hoặc `Compact ESD (Max + Auto User)` sẽ hiện prompt nhập tên user (mặc định `Admin`, mật khẩu rỗng, bỏ qua OOBE). Chọn `Manual OOBE` để tự tạo user trên màn hình Windows Setup.
- **Qua CLI:** Dùng `--username <TenUser>` (bỏ trống hoặc không truyền để dùng Manual OOBE).

### Toàn bộ tham số CLI (`tui.bat` / `work\bin\Base11.exe`)

| Tham số | Mô tả |
|---|---|
| `--rebuild` | Ép biên dịch lại `work\bin\Base11.exe` (chỉ áp dụng ở `tui.bat`; mặc định đã tự biên dịch khi file `.cs` thay đổi). |
| `--iso <path>` | Đường dẫn file ISO Windows 11 26H2 gốc. Bỏ trống sẽ mở TUI. |
| `--profile <name>` | Tên profile trong `profiles/` (`base`, `dev`, `tech`). Mặc định: `base`. |
| `--profile-path <path>` | Đường dẫn file profile `.json` tùy chỉnh bất kỳ. |
| `--edition <name>` | Tên Edition trong WIM/ESD. Mặc định: `Windows 11 Pro`. |
| `--username <name>` | Tạo sẵn tài khoản Local Admin Zero-OOBE (mật khẩu rỗng). |
| `--offline` | Đóng gói các bộ cài offline đã khai báo vào ISO. |
| `--esd` | Nén `install.wim` thành `install.esd` (`/Compress:recovery`) để ISO nhỏ nhất. |
| `--output <path>` | Đường dẫn xuất file ISO (file `.sha256` tạo cạnh bên). |
| `--work-dir <path>` | Thư mục tạm giải nén/mount (cần trống >= 25 GB). |
| `--lang <locale>` | Ép `UILanguage` trong `autounattend.xml` (mặc định tự nhận diện từ WIM). |
| `--packages-file <path>` | File JSON ghi đè danh sách `offline_installers`, `winget_packages`, `plugins`. |
| `--keep-work` | Giữ lại `work\iso_extract` và `work\mount` sau khi build xong để debug. |
| `--dry-run` | Kiểm tra môi trường và in kế hoạch hợp nhất profile mà không mount/sửa ảnh. |
| `--pause` | Dừng chờ bấm Enter khi kết thúc. |

### Ví dụ chạy Headless CLI

```bat
:: 1. Xem truoc ke hoach hop nhat profile (khong sua anh)
.\tui.bat --iso "C:\ISO\Win11_26H2.iso" --profile-path "profiles\custom\workstation.json" --dry-run

:: 2. Build ban base gon nhe, nen LZX, user 'Kien', kem bo cai offline
.\tui.bat --iso "C:\ISO\Win11_26H2.iso" --profile base --edition "Windows 11 Pro" --username Kien --offline

:: 3. Build ban dev sieu gon bang ESD
.\tui.bat --iso "C:\ISO\Win11_26H2.iso" --profile dev --username Dev --offline --esd
```

---

## 8. Kiểm thử & Đọc Log

- **Tạo VM test tự động** (VMware Workstation hoặc Hyper-V Gen 2):

```powershell
.\scripts\Test-VM.ps1 -IsoPath ".\output\Base11_26H2_base.iso" -SimulateLegacyHardware -Start
```

- **Log trên máy Host (quá trình build ISO):** `logs\build_YYYYMMDD_HHMMSS.log`.
- **Log trên máy Guest sau khi cài Windows:**
  - `C:\Base11\setup-complete.log`: kết quả Power Plan, Scheduled Tasks, Plugins (bao gồm `remove-edge`), Offline Installers và mã lỗi chi tiết.
  - `C:\Base11\install.log`: kết quả cài `winget` online (chỉ có khi profile có `winget_packages`).
- **Quy tắc an toàn bắt buộc khi custom:** Không tắt Windows Defender, Firewall, SmartScreen, Windows Update (`wuauserv`, `UsoSvc`, `BITS`, `DoSvc`), Microsoft Store, `winget` hay gỡ Edge WebView2 Runtime.
