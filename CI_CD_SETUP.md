# Hướng dẫn CI/CD & Xuất APK Tự Động (RPoke)

## 1. Kiến trúc CI/CD đã thiết lập

| File | Chức năng | Khi nào chạy |
|---|---|---|
| `.github/workflows/ci-server-admin.yml` | Kiểm tra cú pháp Server JS, chạy 12 bài integration smoke test trên **MongoDB 7** thật, build Web Admin (Vite), kiểm tra tĩnh toàn bộ C# + JSON | Mọi push / PR vào `main` |
| `.github/workflows/cd-server-docker.yml` | Build Docker image (Server + Web Admin đã biên dịch + 9 JSON catalog) và đẩy lên `ghcr.io/<owner>/rpoke-server`; kích hoạt webhook deploy nếu có | Push vào `main` (thay đổi `server/`, `admin/`, `Dockerfile`) hoặc chạy tay |
| `.github/workflows/build-android-apk.yml` | Tự động build file **Android `.apk`** (hoặc `.aab`) bằng **GameCI (`unity-builder@v4`)**, upload Artifact và tạo GitHub Release khi push tag `v*` | Tag `v*`, chạy tay (`workflow_dispatch`), hoặc push `main` khi bật biến `ENABLE_UNITY_CI=true` |
| `.github/workflows/unity-license-activation.yml` | Tạo file `.alf` để kích hoạt license Unity Personal miễn phí cho CI | Chạy tay (`workflow_dispatch`) |
| `Dockerfile` / `.dockerignore` / `docker-compose.yml` | Đóng gói Server + Web Admin + MongoDB chạy 1 lệnh `docker compose up -d --build` | Triển khai VPS / local |
| `server/scripts/smoke-test.js` | Bộ 12 bài kiểm thử tích hợp API (`npm test` trong `server/`) | CI tự chạy hoặc chạy local |

---

## 2. Những thứ bạn cần cấu hình trên GitHub

Vào **GitHub Repo → Settings → Secrets and variables → Actions**.

### A. Bắt buộc để build APK tự động (`build-android-apk.yml`)

**Cách 1 — Unity Personal (miễn phí):**
1. Vào tab **Actions** → chạy workflow **`Unity - Request License Activation (.alf)`**.
2. Tải artifact `Unity-Activation-File` (chứa file `.alf`).
3. Đăng nhập [https://license.unity3d.com/manual](https://license.unity3d.com/manual), upload `.alf` để tải file `.ulf`.
4. Tạo **Repository Secret**:
   - `UNITY_LICENSE`: dán toàn bộ nội dung file `.ulf`.

**Cách 2 — Unity Pro / Plus:**
- `UNITY_EMAIL`
- `UNITY_PASSWORD`
- `UNITY_SERIAL`

**Bật auto-build mỗi khi push `main`:**
- Tạo **Repository Variable**: `ENABLE_UNITY_CI` = `true`
  *(Trước khi bật biến này, push `main` không chạy build Unity để tránh báo đỏ; vẫn có thể chạy tay hoặc push tag `v*`.)*

> **Lưu ý Unity version:** Dự án dùng Unity `6000.6.10f1`. Nếu GameCI chưa có sẵn image mặc định tương ứng, bạn có thể điền `custom_image` khi chạy tay (ví dụ `unityci/editor:6000.6.10f1-android-4` hoặc kiểm tra tag mới nhất trên Docker Hub `unityci/editor`).

### B. Ký APK Release (tuỳ chọn — không có vẫn xuất được APK debug)

Tạo keystore trên máy:
```bash
keytool -genkey -v -keystore user.keystore -alias pokemaster -keyalg RSA -keysize 2048 -validity 10000
base64 -w 0 user.keystore   # PowerShell: [Convert]::ToBase64String([IO.File]::ReadAllBytes("user.keystore"))
```
Thêm 4 **Secrets**:
- `ANDROID_KEYSTORE_BASE64`
- `ANDROID_KEYSTORE_PASS`
- `ANDROID_KEYALIAS_NAME`
- `ANDROID_KEYALIAS_PASS`

### C. Kết nối Database & Server Production

- **CI (`ci-server-admin.yml`)**: **Không cần tạo DB**, workflow tự khởi động container `mongo:7` tạm thời để test!
- **Deploy Server (`docker-compose.yml` / VPS / Render / Railway)**:
  - `MONGODB_URI`: chuỗi kết nối **MongoDB Atlas** (khuyến nghị) hoặc dùng sẵn service `mongo` trong `docker-compose.yml`.
  - `ADMIN_API_KEY`: khoá bí mật bảo vệ toàn bộ API quản trị (khớp với `VITE_ADMIN_API_KEY` khi build Admin).
  - `CORS_ORIGIN`: domain Web Admin (mặc định `*`).
- **Tạo GitHub Secrets / Variables cho CD & APK kết nối Server thật:**
  - Secret `ADMIN_API_KEY` (dùng khi build Admin trong Docker).
  - Secret `DEPLOY_WEBHOOK_URL` *(tuỳ chọn)*: URL webhook tự deploy lại của Render / Railway / Coolify / Dokploy.
  - Variable `ADMIN_API_BASE_URL` *(ví dụ `https://api.tenmien.com/api`)* & `ADMIN_WS_URL` *(ví dụ `wss://api.tenmien.com/ws`)*.
  - Variable `GAME_API_BASE_URL` & `GAME_WS_URL` — CI sẽ tự ghi `Assets/Resources/server_config.json` trước khi build APK (đã hỗ trợ đọc runtime trong `GameServerClient.cs`), giúp APK trên điện thoại kết nối thẳng tới server thật thay vì `localhost`!

---

## 3. Lưu ý trước khi phát hành APK thật

1. **Application Identifier (Package Name):** Trong `ProjectSettings/ProjectSettings.asset`, `applicationIdentifier.Android` hiện đang là mặc định `com.UnityTechnologies.com.unity.template.urpblank`. Nên đổi thành tên riêng (ví dụ `com.yourstudio.pokemaster`) trong Unity Player Settings trước khi đẩy lên Google Play.
2. **HTTP vs HTTPS:** Nếu `GAME_API_BASE_URL` là `http://` (không phải `https://`), Android 9+ mặc định chặn cleartext traffic → khuyến nghị dùng `https://` + `wss://` (qua Cloudflare / Nginx / Caddy).
3. **Commit đầu tiên:** Hiện branch `main` chưa có commit nào. Sau khi bạn `git add . && git commit && git push -u origin main`, CI sẽ tự chạy ngay!
4. **Phát hành APK tự động bằng tag:**
   ```bash
   git tag v0.1.0
   git push origin v0.1.0
   ```
   GitHub Actions sẽ tự build APK và đính kèm vào **GitHub Releases**.

---

## 4. Chạy local nhanh

```bash
# Test cú pháp & 12 bài API smoke test (cô lập bằng mongodb-memory-server hoặc MONGODB_URI)
cd server
npm run check
npm test

# Chạy toàn bộ Server + Web Admin + MongoDB bằng Docker
docker compose up -d --build
```
