using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AttendanceSystem.Models
{
    public class Attendance
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "User ID is required.")]
        public int UserId { get; set; }

        [Required(ErrorMessage = "Check-in time is required.")]
        public DateTime CheckIn { get; set; }

        public DateTime? CheckOut { get; set; }

        [Required(ErrorMessage = "Attendance status is required.")]
        public AttendanceStatus Status { get; set; }

        [Required(ErrorMessage = "Attendance type is required.")]
        public AttendanceType AttendanceType { get; set; }

        [StringLength(100)]
        public string LocationName { get; set; }

        public int? LocationId { get; set; }
        public Location Location { get; set; }

        [StringLength(500)]
        public string DeviceInfo { get; set; }

        // GPS & Ảnh
        public double? CheckInLatitude { get; set; }
        public double? CheckInLongitude { get; set; }
        public double? CheckOutLatitude { get; set; }
        public double? CheckOutLongitude { get; set; }
        public string? CheckInPhotoUrl { get; set; }
        public string? CheckOutPhotoUrl { get; set; }

        // Audit (Điều chỉnh công)
        public int? AdjustedBy { get; set; }
        public DateTime? AdjustedAt { get; set; }
        public string? AdjustmentReason { get; set; }

        // --- PHẦN QUAN TRỌNG BẠN ĐANG THIẾU ---
        public int? WorkScheduleId { get; set; } // Liên kết với lịch làm việc

        [ForeignKey("WorkScheduleId")]
        public WorkSchedule? WorkSchedule { get; set; }
        // ---------------------------------------

        public User User { get; set; }
    }
}