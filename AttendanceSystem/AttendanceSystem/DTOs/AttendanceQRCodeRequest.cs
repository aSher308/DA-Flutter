namespace AttendanceSystem.DTOs
{
    public class AttendanceQRCodeRequest
    {
        public string QRCodeContent { get; set; } // Chuỗi bí mật quét được
        public double? Latitude { get; set; }     // Tọa độ lúc quét
        public double? Longitude { get; set; }
        public string DeviceInfo { get; set; }    // Tên điện thoại (VD: iPhone 12)
    }
}