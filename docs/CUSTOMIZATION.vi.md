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
| `remove_onedrive` | `bool` | Xóa bộ cài `OneDriveSetup.exe` offline và shortcut mặc định (mặc định `true`; đặt `false` ở profile con nếu muốn giữ OneDrive). |
| `auto_launch_installer` | `bool` | Tự động mở `Base11AppInstaller.exe` ở lần đăng nhập đầu tiên qua `FirstLogonCommands` khi profile có `winget_packages` online (mặc định `true`; đặt `false` để chỉ mở thủ công qua shortcut Desktop). |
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
    "oem_model": "Base11 {VERSION} - Workstation"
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
| `cs` | `specialize` và/hoặc `offline` | Tự động biên dịch bởi `csc.exe` thành `<name>.exe` lúc build ISO, xác thực SHA-256 và chạy trực tiếp. Hỗ trợ `offline_args` để 1 module chạy cả 2 giai đoạn `offline` + `specialize`. |
| `bat` / `cmd` | `specialize` hoặc `offline` | `cmd.exe /c "<script>" <args>` (working directory là thư mục plugin). |
| `ps1` | `specialize` hoặc `offline` | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File "<script>" <args>`. |
| `reg` | `specialize` | `reg.exe import "<file.reg>"`. |
| `msi` | `specialize` | `msiexec.exe /i "<file.msi>" <args>` (mặc định `/qn /norestart`). |
| `exe` | `specialize` | Chạy trực tiếp `"<file.exe>" <args>`. |

### Hậu kiểm (`verify`) & Chuẩn C# Plugin SDK

- **Plugin đơn giản (`bat`/`ps1`/`reg`/`msi`/`exe`):** Khai báo thêm object `"verify"` với `"files_absent"` và/hoặc `"files_present"` (hỗ trợ biến môi trường như `%ProgramFiles(x86)%` và wildcard `*`). `Base11Provisioner` tự kiểm tra và ghi `[OK]`/`[WARN]` vào `C:\Base11\setup-complete.log`.
- **Chuẩn C# Plugin SDK (`src/native/Common/PluginSdk.cs`):** Tự động được `csc.exe` liên kết vào mọi plugin `"type": "cs"`. Chỉ cần kế thừa `Base11Plugin`, ghi đè các hook cần dùng (`OnOffline`, `OnSpecialize`, `OnVerify`) và gọi `PluginRunner.Run(new MyPlugin(), args)` trong `Main()`. Nếu cần thêm thư viện `.NET Framework 4.8` (như `System.Management.dll`, `System.Net.Http.dll`), khai báo mảng `"references"` trong JSON.

| API trên `PluginContext` | Chức năng |
|---|---|
| `ctx.Log.Ok / Info / Warn / Error` | Ghi log chuẩn hóa, tự động chuyển vào `C:\Base11\setup-complete.log`. |
| `ctx.Run(exe, args, timeoutMs)` | Chạy tiến trình ẩn trong `ctx.PluginDir`, trả về `ExitCode`, `StdOut`, `StdErr`. |
| `ctx.PatchProtectedFile(path, fn)` | Tự sao lưu ACL, lấy quyền, sửa file hệ thống của `TrustedInstaller` và luôn khôi phục ACL gốc trong `finally`. |
| `ctx.MountPath(rel)` / `ctx.PluginFile(name)` | Lấy đường dẫn trong WIM đang mount (`--offline`) hoặc file đi kèm trong thư mục plugin. |
| `ctx.PathExists / AssertFileAbsent / AssertFilePresent` | Hỗ trợ biến `%ENV%` và wildcard `*` để hậu kiểm. |
| `ctx.GetRegString / SetRegDWord / SetRegString` | Đọc/ghi Registry gọn nhẹ. |

Mẫu khung chuẩn cho plugin C# (`plugins/my-plugin/MyPlugin.cs`):

```csharp
using Base11.PluginSdk;

internal sealed class MyPlugin : Base11Plugin
{
    public override int OnOffline(PluginContext ctx)
    {
        ctx.Log.Info("Mounted WIM at: " + ctx.MountDir);
        return 0;
    }

    public override int OnSpecialize(PluginContext ctx)
    {
        ctx.Log.Ok("Applied custom guest logic.");
        return 0;
    }

    public override int OnVerify(PluginContext ctx)
    {
        ctx.AssertFilePresent(@"%SystemRoot%\System32\cmd.exe", "cmd.exe OK", "cmd.exe missing");
        return 0;
    }

    private static int Main(string[] args) { return PluginRunner.Run(new MyPlugin(), args); }
}
```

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

- **Từ URL:** Khai báo `url` (hỗ trợ link trực tiếp `https://...` hoặc `github-latest://owner/repo/asset-*.msi` để luôn tự tải bản GitHub Release mới nhất) và tùy chọn `sha256` để ghim hash. Builder tự tải về `installers/plugins/<id>/` khi chưa có.
- **Từ máy cục bộ (Local):** Đặt file vào `plugins/<id>/<filename>` (không cần `url`). Builder tự copy vào cache và tính SHA-256 khi đóng gói.

### Ví dụ Plugin module C# (`plugins/remove-edge/RemoveEdge.cs`)

```json
{
  "id": "remove-edge",
  "name": "Remove Microsoft Edge (C# module + ShadowWhisperer, preserves WebView2)",
  "enabled": true,
  "type": "cs",
  "filename": "RemoveEdge.cs",
  "offline_args": "--offline \"{MOUNT}\"",
  "args": "-auto",
  "files": [
    {
      "filename": "Edge.bat",
      "url": "https://raw.githubusercontent.com/ShadowWhisperer/Remove-MS-Edge/main/Batch/Edge.bat"
    },
    {
      "filename": "setup.x64.exe",
      "url": "https://raw.githubusercontent.com/ShadowWhisperer/Remove-MS-Edge/main/_Source/setup.x64.exe",
      "sha256": "0950336e0d633eb645e0cf66780d2102a182caa184264d4f62146fe229f636e7"
    }
  ]
}
```

### Ví dụ Plugin đơn giản có hậu kiểm khai báo (`verify`)

```json
{
  "id": "simple-cleanup",
  "name": "Simple batch cleanup with automatic verification",
  "enabled": true,
  "type": "bat",
  "filename": "cleanup.bat",
  "verify": {
    "files_absent": ["%ProgramFiles(x86)%\\Example\\bloat.exe"],
    "files_present": ["%SystemRoot%\\System32\\cmd.exe"]
  }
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
- Trường `url` hỗ trợ link trực tiếp `https://...`, `github-latest://owner/repo/asset-*.msi`, và **`winget://<PackageId>`** (hoặc `winget://<PackageId>?type=wix` để tự tra `Installer Url` + `Installer SHA256` chính thức từ `winget show` và tự kiểm tra hash). Nếu bỏ trống `url`, Builder tự dùng `winget_id`.
- `Base11Provisioner.exe` chỉ chạy file có trong manifest `packages.json` và khớp SHA-256 100%.
- Mọi gói `.msixbundle`, `.msix`, `.appxbundle`, `.appx` trong `offline_installers` (ví dụ `WindowsTerminal.msixbundle`) đều được tự động cài thẳng vào ảnh offline qua DISM `/Add-ProvisionedAppxPackage /SkipLicense`.

```json
{
  "name": "7-Zip x64",
  "winget_id": "7zip.7zip",
  "filename": "7z-x64.msi",
  "url": "winget://7zip.7zip",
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

Trong profile JSON, có thể tắt toàn bộ branding bằng `"branding": { "enabled": false }` hoặc chỉ đổi đường dẫn ảnh trong mục `branding`. Dùng placeholder `{VERSION}` trong `oem_model` (hoặc giá trị chuỗi registry) để tự động thay bằng `DisplayVersion` đọc từ WIM gốc (ví dụ `24H2`, `25H2`, `26H2`).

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
| `--iso <path>` | Đường dẫn file ISO Windows 11 gốc. Bỏ trống sẽ mở TUI. |
| `--profile <name>` | Tên profile trong `profiles/` (`base`, `dev`, `tech`). Mặc định: `base`. |
| `--profile-path <path>` | Đường dẫn file profile `.json` tùy chỉnh bất kỳ. |
| `--edition <name>` | Tên Edition trong WIM/ESD. Mặc định: `Windows 11 Pro`. |
| `--username <name>` | Tạo sẵn tài khoản Local Admin Zero-OOBE (mật khẩu rỗng). |
| `--computer-name <name>` | Đặt `ComputerName` ở giai đoạn `specialize` (NetBIOS tối đa 15 ký tự). |
| `--timezone <tz>` | Múi giờ Windows (ví dụ `SE Asia Standard Time`), `auto` (theo máy host, mặc định), hoặc `off`. |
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
.\tui.bat --iso "C:\ISO\Win11.iso" --profile-path "profiles\custom\workstation.json" --dry-run

:: 2. Build ban base gon nhe, nen LZX, user 'Kien', kem bo cai offline
.\tui.bat --iso "C:\ISO\Win11.iso" --profile base --edition "Windows 11 Pro" --username Kien --offline

:: 3. Build ban dev sieu gon bang ESD
.\tui.bat --iso "C:\ISO\Win11.iso" --profile dev --username Dev --offline --esd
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
