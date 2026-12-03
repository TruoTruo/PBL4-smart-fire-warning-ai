-- ============================================================
-- 009_device_maintenance_until.sql  (MySQL 8.0+)
-- Chế độ bảo trì có thời hạn: quản trị viên đặt "Bảo trì đến lúc…",
-- hết giờ web tự chuyển trạm về Active (bật lại báo động).
--   MaintenanceUntil  NULL = không đặt hạn (bảo trì đến khi tắt tay)
--
-- Chạy trên database ĐÃ CÓ SẴN, sau 002 → 008.
-- Database tạo mới từ migrations/schema.sql thì đã có sẵn cột này.
-- Chạy lại nhiều lần cũng không lỗi (chỉ thêm khi chưa có).
-- ============================================================

SET NAMES utf8mb4;

USE SmartFireDB;

SET @sql := IF(
    (SELECT COUNT(*) FROM information_schema.COLUMNS
     WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Devices' AND COLUMN_NAME = 'MaintenanceUntil') = 0,
    'ALTER TABLE Devices ADD COLUMN MaintenanceUntil DATETIME NULL AFTER MaintenanceIntervalDays',
    'SELECT ''MaintenanceUntil đã có, bỏ qua'' AS ThongBao');
PREPARE stmt FROM @sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

-- Kiểm tra nhanh:
-- SELECT DeviceId, Status, MaintenanceUntil FROM Devices;
