using AttendanceSystem.DTOs;
using AttendanceSystem.Models;
using AttendanceSystem.Data;
using AttendanceSystem.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;
using Hangfire;
using AttendanceSystem.Exceptions;

namespace AttendanceSystem.Services
{
    public class AttendanceService : IAttendanceService
    {
        private readonly AppDbContext _context;

        // Mã bí mật của công ty (Nên lưu trong appsettings.json, ở đây hardcode cho demo)
        private const string VALID_QR_CODE = "MyCompany_Secret_QR_2024";

        public AttendanceService(AppDbContext context)
        {
            _context = context;
        }

        // =========================================================================
        // 1. CÁC HÀM HỖ TRỢ (PRIVATE)
        // =========================================================================

        private static double CalculateDistance(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371000; // Bán kính trái đất (mét)
            double dLat = (lat2 - lat1) * Math.PI / 180;
            double dLon = (lon2 - lon1) * Math.PI / 180;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                       Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) *
                       Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
            return R * c;
        }

        private static DateTime GetVietnamTime()
        {
            try
            {
                // Cố gắng lấy múi giờ Windows
                return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"));
            }
            catch
            {
                // Fallback cho Linux/Docker (nếu không tìm thấy ID trên)
                return DateTime.UtcNow.AddHours(7);
            }
        }

        private static AttendanceResponse ToResponse(Attendance a, User? user)
        {
            return new AttendanceResponse
            {
                Id = a.Id,
                UserId = a.UserId,
                FullName = user?.FullName ?? "",
                CheckIn = a.CheckIn,
                CheckOut = a.CheckOut,
                Status = a.Status.ToString(),
                AttendanceType = a.AttendanceType.ToString(),
                LocationName = a.LocationName,
                DeviceInfo = a.DeviceInfo,
                CheckInPhotoUrl = a.CheckInPhotoUrl,
                CheckOutPhotoUrl = a.CheckOutPhotoUrl,
                CheckInLatitude = a.CheckInLatitude,
                CheckInLongitude = a.CheckInLongitude,
                CheckOutLatitude = a.CheckOutLatitude,
                CheckOutLongitude = a.CheckOutLongitude,
                AdjustmentReason = a.AdjustmentReason,
                AdjustedByName = a.AdjustedBy.HasValue ? user?.FullName : null,
                AdjustedAt = a.AdjustedAt
            };
        }

        // =========================================================================
        // 2. LOGIC CHẤM CÔNG QR CODE (MỚI)
        // =========================================================================

        public async Task<AttendanceResponse> CheckInByQRCodeAsync(int userId, AttendanceQRCodeRequest request)
        {
            // 1. Validate mã QR
            if (request.QRCodeContent != VALID_QR_CODE)
            {
                throw new AppException("Mã QR không hợp lệ hoặc sai địa điểm.");
            }

            var today = GetVietnamTime().Date;

            // 2. Kiểm tra đã check-in chưa
            var existing = await _context.Attendances
                .FirstOrDefaultAsync(a => a.UserId == userId && a.CheckIn.Date == today);

            if (existing != null)
                throw new AppException("Bạn đã check-in ngày hôm nay rồi.");

            // 3. Tìm ca làm việc PHÙ HỢP NHẤT
            // Lấy tất cả các ca trong ngày của user
            var schedules = await _context.WorkSchedules
                .Include(ws => ws.Shift)
                .Where(ws => ws.UserId == userId && ws.WorkDate == today)
                .ToListAsync();

            if (!schedules.Any())
                throw new AppException("Hôm nay bạn không có lịch làm việc.");

            var currentTimeOfDay = GetVietnamTime().TimeOfDay; 

            var schedule = schedules
                .Where(s => s.Status != "Worked" && s.Status != "Working") 
                .OrderBy(s => Math.Abs((s.Shift.StartTime - currentTimeOfDay).TotalMinutes))
                .FirstOrDefault();

            // Trường hợp đặc biệt: Nếu không tìm thấy ca nào chưa làm (tức là đã làm hết rồi hoặc user cố tình check-in lại)
            // Thì fallback về ca gần nhất bất kể trạng thái để báo lỗi "đã checkin" ở bước validation trên
            if (schedule == null)
            {
                schedule = schedules.OrderBy(s => Math.Abs((s.Shift.StartTime - currentTimeOfDay).TotalMinutes)).First();
            }

            if (schedule == null)
                throw new AppException("Hôm nay bạn không có lịch làm việc.");

            // 4. Lưu lịch sử quét QR (Audit Log)
            var qrEntry = new QRCodeEntry
            {
                UserId = userId,
                QRCodeData = request.QRCodeContent,
                ScanTime = GetVietnamTime(),
                ScanType = ScanType.CheckIn,
                DeviceInfo = request.DeviceInfo
            };
            _context.QRCodeEntries.Add(qrEntry);

            // 5. Tạo bản ghi chấm công
            var vietnamNow = GetVietnamTime();
            var expectedCheckIn = today.Add(schedule.Shift.StartTime);

            // Logic tính đi muộn (cho phép trễ 15p)
            var status = vietnamNow > expectedCheckIn.AddMinutes(15)
                ? AttendanceStatus.Late
                : AttendanceStatus.OnTime;

            var attendance = new Attendance
            {
                UserId = userId,
                CheckIn = vietnamNow,
                Status = status,
                AttendanceType = AttendanceType.QR, // Đánh dấu loại là QR
                LocationName = "QR Check-in",
                DeviceInfo = request.DeviceInfo,
                CheckInLatitude = request.Latitude,
                CheckInLongitude = request.Longitude,
                WorkScheduleId = schedule.Id
            };

            _context.Attendances.Add(attendance);

            // Cập nhật trạng thái lịch
            schedule.Status = "Working";

            await _context.SaveChangesAsync();

            var user = await _context.Users.FindAsync(userId);
            return ToResponse(attendance, user);
        }

        // =========================================================================
        // 3. LOGIC CHẤM CÔNG GPS (CŨ - GIỮ NGUYÊN)
        // =========================================================================

        public async Task<AttendanceResponse> CheckInAsync(AttendanceCheckInRequest request)
        {
            var today = GetVietnamTime().Date;

            var existing = await _context.Attendances.FirstOrDefaultAsync(a => a.UserId == request.UserId && a.CheckIn.Date == today);
            if (existing != null) throw new AppException("Đã check-in trong ngày hôm nay");

            var schedule = await _context.WorkSchedules.Include(ws => ws.Shift)
                                     .FirstOrDefaultAsync(ws => ws.UserId == request.UserId && ws.WorkDate == today);
            if (schedule == null) throw new AppException("Hôm nay bạn không có lịch làm việc");

            var location = await _context.Locations.FirstOrDefaultAsync(l => l.Name == request.LocationName);
            if (location == null) throw new AppException("Không tìm thấy địa điểm hợp lệ để check-in");

            // Kiểm tra khoảng cách
            if (request.Latitude.HasValue && request.Longitude.HasValue)
            {
                double distance = CalculateDistance(request.Latitude.Value, request.Longitude.Value, location.Latitude, location.Longitude);
                if (distance > location.RadiusInMeters)
                {
                    throw new AppException("Bạn đang ở ngoài phạm vi cho phép (" + Math.Round(distance) + "m)");
                }
            }

            var vietnamNow = GetVietnamTime();
            var expectedCheckIn = today.Add(schedule.Shift.StartTime);
            var diffCheckIn = (vietnamNow - expectedCheckIn).TotalMinutes;
            var status = diffCheckIn > 15 ? AttendanceStatus.Late : AttendanceStatus.OnTime;

            var attendance = new Attendance
            {
                UserId = request.UserId,
                CheckIn = vietnamNow,
                Status = status,
                AttendanceType = request.AttendanceType,
                LocationName = request.LocationName,
                LocationId = location.Id,
                DeviceInfo = request.DeviceInfo,
                CheckInLatitude = request.Latitude,
                CheckInLongitude = request.Longitude,
                CheckInPhotoUrl = request.PhotoUrl,
                WorkScheduleId = schedule.Id
            };

            _context.Attendances.Add(attendance);
            schedule.Status = "Working";
            await _context.SaveChangesAsync();

            var user = await _context.Users.FindAsync(request.UserId);
            return ToResponse(attendance, user);
        }

        public async Task<AttendanceResponse> CheckOutAsync(AttendanceCheckOutRequest request)
        {
            var today = GetVietnamTime().Date;

            var attendance = await _context.Attendances.FirstOrDefaultAsync(a => a.UserId == request.UserId && a.CheckIn.Date == today);
            if (attendance == null) throw new AppException("Chưa check-in trong ngày hôm nay");
            if (attendance.CheckOut.HasValue) throw new AppException("Đã check-out trước đó");

            var schedule = await _context.WorkSchedules.Include(ws => ws.Shift)
                                    .FirstOrDefaultAsync(ws => ws.UserId == request.UserId && ws.WorkDate == today);

            // Logic tìm location để validate (nếu cần)
            var location = await _context.Locations.FirstOrDefaultAsync(l => l.Name == attendance.LocationName);

            if (location != null && request.Latitude.HasValue && request.Longitude.HasValue)
            {
                double distance = CalculateDistance(request.Latitude.Value, request.Longitude.Value, location.Latitude, location.Longitude);
                if (distance > location.RadiusInMeters)
                {
                    // Tùy chọn: Có thể throw lỗi hoặc chỉ cảnh báo
                    // throw new AppException("Bạn đang ở ngoài phạm vi cho phép để check-out");
                }
            }

            var vietnamNow = GetVietnamTime();

            // Logic tính về sớm
            if (schedule != null)
            {
                var expectedCheckOut = today.Add(schedule.Shift.EndTime);
                // Nếu về sớm quá 15 phút
                if (vietnamNow < expectedCheckOut.AddMinutes(-15))
                {
                    attendance.Status = AttendanceStatus.LeaveEarly;
                }

                schedule.Status = "Worked"; // Đánh dấu đã hoàn thành ca
            }

            attendance.CheckOut = vietnamNow;
            attendance.CheckOutLatitude = request.Latitude;
            attendance.CheckOutLongitude = request.Longitude;
            attendance.CheckOutPhotoUrl = request.PhotoUrl;
            attendance.DeviceInfo = request.DeviceInfo;

            await _context.SaveChangesAsync();

            var user = await _context.Users.FindAsync(request.UserId);
            return ToResponse(attendance, user);
        }

        // =========================================================================
        // 4. CÁC HÀM QUẢN LÝ & BÁO CÁO
        // =========================================================================

        public async Task AutoMarkAbsentAsync(DateTime date)
        {
            var schedules = await _context.WorkSchedules
                .Where(ws => ws.WorkDate == date && (ws.Status == null || ws.Status == "Assigned"))
                .ToListAsync();

            foreach (var schedule in schedules)
            {
                var exists = await _context.Attendances
                    .AnyAsync(a => a.UserId == schedule.UserId && a.CheckIn.Date == date);

                if (!exists)
                {
                    _context.Attendances.Add(new Attendance
                    {
                        UserId = schedule.UserId,
                        CheckIn = date.AddHours(23).AddMinutes(59), // Cuối ngày
                        Status = AttendanceStatus.Absent,
                        AttendanceType = AttendanceType.None,
                        LocationName = "System Auto",
                        DeviceInfo = "Auto Job",
                        CheckInPhotoUrl = null,
                        CheckInLatitude = null,
                        CheckInLongitude = null,
                        WorkScheduleId = schedule.Id
                    });

                    schedule.Status = "Absent";
                }
            }

            await _context.SaveChangesAsync();
        }

        public static void ScheduleDailyAbsentJob()
        {
            RecurringJob.AddOrUpdate<IAttendanceService>(
                "auto-mark-absent",
                service => service.AutoMarkAbsentAsync(GetVietnamTime().AddDays(-1).Date), // Chạy cho ngày hôm qua
                "0 1 * * *" // 1:00 AM mỗi ngày
            );
        }

        public async Task<List<AttendanceResponse>> GetAllAsync(int? userId, DateTime? fromDate, DateTime? toDate, string? status)
        {
            var query = _context.Attendances.Include(a => a.User).AsQueryable();

            if (userId.HasValue) query = query.Where(a => a.UserId == userId);
            if (fromDate.HasValue) query = query.Where(a => a.CheckIn.Date >= fromDate.Value.Date);
            if (toDate.HasValue) query = query.Where(a => a.CheckIn.Date <= toDate.Value.Date);
            if (!string.IsNullOrEmpty(status) && Enum.TryParse<AttendanceStatus>(status, out var s))
                query = query.Where(a => a.Status == s);

            var list = await query.OrderByDescending(a => a.CheckIn).ToListAsync();
            return list.Select(a => ToResponse(a, a.User)).ToList();
        }

        public async Task<AttendanceResponse?> GetByIdAsync(int id)
        {
            var att = await _context.Attendances.Include(a => a.User).FirstOrDefaultAsync(a => a.Id == id);
            return att == null ? null : ToResponse(att, att.User);
        }

        public async Task<bool> UpdateAsync(AttendanceUpdateRequest request)
        {
            var att = await _context.Attendances.FindAsync(request.Id);
            if (att == null) return false;

            if (request.NewCheckIn.HasValue)
                att.CheckIn = request.NewCheckIn.Value;

            if (request.NewCheckOut.HasValue)
                att.CheckOut = request.NewCheckOut.Value;

            if (request.NewStatus.HasValue)
                att.Status = request.NewStatus.Value;

            att.AdjustmentReason = request.AdjustmentReason;
            att.AdjustedBy = request.AdjustedBy;
            att.AdjustedAt = GetVietnamTime();

            await _context.SaveChangesAsync();
            return true;
        }

        public async Task<byte[]> ExportToExcelAsync(int? userId, DateTime? fromDate, DateTime? toDate)
        {
            var data = await GetAllAsync(userId, fromDate, toDate, null);
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using var package = new ExcelPackage();
            var sheet = package.Workbook.Worksheets.Add("Attendance");

            // Header
            sheet.Cells[1, 1].Value = "Họ tên";
            sheet.Cells[1, 2].Value = "Ngày";
            sheet.Cells[1, 3].Value = "Check-In";
            sheet.Cells[1, 4].Value = "Check-Out";
            sheet.Cells[1, 5].Value = "Trạng thái";
            sheet.Cells[1, 6].Value = "Vị trí";
            sheet.Cells[1, 7].Value = "Loại chấm công";

            for (int i = 0; i < data.Count; i++)
            {
                var d = data[i];
                sheet.Cells[i + 2, 1].Value = d.FullName;
                sheet.Cells[i + 2, 2].Value = d.CheckIn.ToString("yyyy-MM-dd");
                sheet.Cells[i + 2, 3].Value = d.CheckIn.ToString("HH:mm");
                sheet.Cells[i + 2, 4].Value = d.CheckOut?.ToString("HH:mm") ?? "";
                sheet.Cells[i + 2, 5].Value = d.Status;
                sheet.Cells[i + 2, 6].Value = d.LocationName;
                sheet.Cells[i + 2, 7].Value = d.AttendanceType;
            }

            sheet.Cells.AutoFitColumns();
            return package.GetAsByteArray();
        }

        // Hàm bổ trợ cho Controller kiểm tra location (giữ nguyên từ file gốc)
        public async Task<LocationCheckResponse> CheckLocationAsync(double latitude, double longitude)
        {
            // Logic tìm location gần nhất (ví dụ đơn giản)
            // Trong thực tế bạn có thể tái sử dụng CalculateDistance để loop qua list locations
            var locations = await _context.Locations.ToListAsync();
            foreach (var loc in locations)
            {
                double distance = CalculateDistance(latitude, longitude, loc.Latitude, loc.Longitude);
                if (distance <= loc.RadiusInMeters)
                {
                    return new LocationCheckResponse
                    {
                        IsValid = true,
                        LocationId = loc.Id,
                        LocationName = loc.Name,
                        RadiusInMeters = loc.RadiusInMeters
                    };
                }
            }

            return new LocationCheckResponse { IsValid = false };
        }
    }
}