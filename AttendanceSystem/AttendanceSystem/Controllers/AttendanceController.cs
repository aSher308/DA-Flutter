using AttendanceSystem.Attributes;
using AttendanceSystem.DTOs;
using AttendanceSystem.Exceptions;
using AttendanceSystem.Services;
using AttendanceSystem.Services.Interfaces;
using Microsoft.AspNetCore.Mvc;
using QRCoder;

namespace AttendanceSystem.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [RequireRole("User", "Admin")]
    public class AttendanceController : ControllerBase
    {
        private readonly IAttendanceService _attendanceService;
        private readonly IAccountService _accountService;
        public AttendanceController(IAttendanceService attendanceService, IAccountService accountService)
        {
            _attendanceService = attendanceService;
            _accountService = accountService;
        }

        // --- API MỚI: TẠO ẢNH QR ĐỂ IN ---
        [HttpGet("generate-qr")]
        [RequireRole("Admin")] // Chỉ Admin mới được lấy mã
        public IActionResult GenerateQRCode()
        {
            const string QR_CONTENT = "MyCompany_Secret_QR_2024"; // Khớp với Service

            using (QRCodeGenerator qrGenerator = new QRCodeGenerator())
            {
                QRCodeData qrCodeData = qrGenerator.CreateQrCode(QR_CONTENT, QRCodeGenerator.ECCLevel.Q);

                // Dùng PngByteQRCode để hỗ trợ đa nền tảng (không cần System.Drawing trên Linux)
                PngByteQRCode qrCode = new PngByteQRCode(qrCodeData);
                byte[] qrCodeImage = qrCode.GetGraphic(20);

                return File(qrCodeImage, "image/png");
            }
        }

        // --- API MỚI: CHECK-IN TỪ APP ---
        [HttpPost("check-in/qr")]
        [RequireRole("User")]
        public async Task<IActionResult> CheckInQR([FromBody] AttendanceQRCodeRequest request)
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            if (userId == null) return Unauthorized();

            try
            {
                var result = await _attendanceService.CheckInByQRCodeAsync(userId.Value, request);
                return Ok(result);
            }
            catch (AppException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { message = "Lỗi hệ thống: " + ex.Message });
            }
        }
        // Check-in
        [HttpPost("check-in")]
        [RequireRole("User")]
        public async Task<IActionResult> CheckIn([FromBody] AttendanceCheckInRequest request)
        {
            var result = await _attendanceService.CheckInAsync(request);
            return Ok(result);
        }
        // Check-out
        [HttpPost("check-out")]
        [RequireRole("User")]
        public async Task<IActionResult> CheckOut([FromBody] AttendanceCheckOutRequest request)
        {
            var result = await _attendanceService.CheckOutAsync(request);
            return Ok(result);
        }

        // Get all Attendance
        [HttpGet]
        [RequireRole("User", "Admin")]
        public async Task<IActionResult> GetAll([FromQuery] int? userId, [FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate, [FromQuery] string? status)
        {
            var currentUserId = HttpContext.Session.GetInt32("UserId");
            if (currentUserId == null) return Unauthorized();

            var isAdmin = await _accountService.IsAdminAsync(currentUserId.Value);
            if (!isAdmin)
            {
                userId = currentUserId.Value; // Ép userId về chính mình
            }

            var list = await _attendanceService.GetAllAsync(userId, fromDate, toDate, status);
            return Ok(list);
        }


        /*        [HttpGet("{id}")]
                public async Task<IActionResult> GetById(int id)
                {
                    var result = await _attendanceService.GetByIdAsync(id);
                    return result == null ? NotFound() : Ok(result);
                }*/

        // Update Attendance
        [HttpPut("adjust")]
        [RequireRole("Admin")]
        public async Task<IActionResult> Update([FromBody] AttendanceUpdateRequest request)
        {
            var result = await _attendanceService.UpdateAsync(request);
            return result ? Ok("Cập nhật chấm công thành công") : NotFound();
        }
        //Xuất file Excel
        [HttpGet("export")]
        [RequireRole("Admin")]
        public async Task<IActionResult> Export([FromQuery] int? userId, [FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate)
        {
            var file = await _attendanceService.ExportToExcelAsync(userId, fromDate, toDate);
            return File(file, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "attendance.xlsx");
        }

        [HttpGet("check-location")]
        public async Task<ActionResult<LocationCheckResponse>> CheckLocation([FromQuery] double latitude, [FromQuery] double longitude)
        {
            var result = await _attendanceService.CheckLocationAsync(latitude, longitude);
            return Ok(result);
        }
    }
}
