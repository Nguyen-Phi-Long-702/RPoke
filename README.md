# RPoke — Source Thống Nhất

Đây là bản tổng hợp thống nhất từ 2 nguồn trong `Source/`:
- `SourcePokeDaiChien-main` (Unity Client, Node.js Server, React Web Admin, Tools)
- `DemoPoke-main` (Tài nguyên game đã giải mã: Audio, UI/Icons, Models 3D `.glb`, UE3 source `.upk`/`.tfc`/`.psk`)

## Cấu trúc thư mục

```text
RPoke/
├── Assets/                    # Unity 6 URP Client (Editor, Game, Resources, Scenes, Settings)
├── Packages/                  # Unity package manifests
├── ProjectSettings/           # Cấu hình Unity project
├── server/                    # Game Server (Node.js + Express + WebSocket + MongoDB)
├── admin/                     # Web Admin (React + Vite + Tailwind CSS)
├── Tools/                     # Script Python trích xuất & xử lý tài nguyên
├── RawAssets/                 # Tài nguyên gốc đã lọc trùng từ DemoPoke-main
│   ├── Audio/                 # SFX (.ogg) & Music (.ogg)
│   ├── UI_Icons/              # Avatars, Bags, Backgrounds, Misc, Skills, Stickers
│   ├── Models_3D/             # Maps, Pokemon (+ skill_vfx), Fashion, Mounts, Dolls, Effects (.glb + previews)
│   ├── UE3_Source/            # Fashion (All_UPKs duy nhất, categories_manifest.json, Psk, Png) & Pokemon (.upk, .tfc)
│   └── Metadata/              # effects_viewer_data.json
├── ARCHITECTURE.md            # Tài liệu kiến trúc tổng thể
├── Hướng dẫn chạy admin và server.txt
└── .gitignore
```

## Những phần trùng / dư đã được loại bỏ

Từ `SourcePokeDaiChien-main`:
- `server/mongodb_data/` (~202 MB) — dữ liệu runtime local MongoDB
- `admin/dist/` — build output có thể tạo lại bằng `npm run build`
- `build/` — log build dừng rỗng (`unity---stop-build.log`)
- `UmodelExport/` (~5.8 MB) — dữ liệu dump tạm
- `notify.log` — file log tạm
- `Tools/__pycache__/` & các ảnh debug `*_emb_0.png`
- `Assets/TutorialInfo/` — file mẫu mặc định của Unity URP template

Từ `DemoPoke-main`:
- Toàn bộ thư mục `js_data/` (~1.34 GB) — bản mã hóa base64 JS của các file `.glb` dùng cho HTML viewer offline
- `Ban_Do_Hoan_Chinh_3D/`: các file `.gltf`, `.bin`, `textures/` (~125.6 MB) — bản giải nén trùng với `.glb`
- `Mo_Hinh_Pokemon_3D/`: 511 file `*.upk)` (~276.5 MB) — bản sao trùng từng byte với 511 file `*.upk`
- `Giai_Ma_Fashion/`: toàn bộ bản sao file trong `Crossover_Dac_Biet`, `Event_Fashion`, `Fashion_Thuong`, `Master_Fashion` (100% trùng SHA-256 với `All_UPKs/` — đã lưu mapping tên & phân loại vào `RawAssets/UE3_Source/Fashion/categories_manifest.json`)
- `Mo_Hinh_Pokemon_3D/`: file rỗng 0 byte `UI_HT_bag_android.tfc`
- Đã che mật khẩu MongoDB Atlas dạng plaintext trong `ARCHITECTURE.md` (cấu hình thực tế đặt trong `server/.env`)
- Các file HTML/Python viewer offline (`view_*.html`, `view_*.py`, `build_view_decrypted_assets_html.py`) phụ thuộc vào `js_data/`

## Chạy Server & Web Admin

```bash
# Server
cd server
npm install
npm run dev

# Web Admin
cd admin
npm install
npm run dev
```

> Lưu ý: `server/.env` đã được bỏ qua trong `.gitignore`. Dùng `server/.env.example` làm mẫu khi cấu hình môi trường mới.
