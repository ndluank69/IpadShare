# Đóng gói IpadShare cho Windows x64

Chạy từ gốc repository trên Windows 11 x64 có .NET SDK 9, .NET Desktop Runtime 9 x64 và trình biên dịch C# của .NET Framework 4.x.

```powershell
dotnet restore windows/IpadMonitor.csproj
dotnet run --project windows/tests
.\windows\setup\package.ps1
```

Script dùng runtime 9.0.x mới nhất có đủ hostfxr, Core và Desktop trong cùng thư mục cài đặt với dotnet.exe. Bản đóng gói dùng runtime riêng, nên hãy build lại khi cập nhật runtime. Script giải nén thử trong windows/obj và xác minh ứng dụng nạp runtime nội bộ, không cài driver hay thay đổi Start Menu trong bước kiểm thử.

Đính kèm hai file trong dist vào GitHub Release của đúng commit cùng mã nguồn tương ứng. Không commit file thực thi, SDK, driver, khóa, log hoặc cấu hình cá nhân. Bộ cài hiện chưa ký Authenticode.

Kiểm tra thủ công trước khi đánh dấu ổn định trên máy Windows mới và máy đã có driver. Kiểm tra cài đặt, tìm kiếm IpadShare trong Start, kết nối USB, cấp và thu hồi quyền, xoay máy, độ phân giải gốc và dự phòng. Kiểm tra cả Apple Devices lẫn Android ADB nếu có thiết bị. Bản Setup không tự gỡ phiên bản cũ.
