-- ============================================================
-- 010_incidents_telegram.sql  (MySQL 8.0+)
-- Sự cố và báo cháy qua Telegram:
--   Incidents          gom các cảnh báo liên tiếp của một trạm thành một sự cố
--   IncidentSteps      dòng thời gian: xác minh, gọi 114, ngắt điện, sơ tán, đã khống chế, ghi chú, tin đã gửi
--   AlertHistory.IncidentId   cảnh báo thuộc sự cố nào
--   Users.TelegramChatId      chat id Telegram nhận báo cháy
--
-- Chạy trên database ĐÃ CÓ SẴN, sau 002 → 009.
-- Database tạo mới từ migrations/schema.sql thì đã có sẵn các bảng, cột này.
-- Chạy lại nhiều lần cũng không lỗi (chỉ thêm khi chưa có).
-- Cảnh báo cũ (trước khi chạy file này) không thuộc sự cố nào.
-- ============================================================

SET NAMES utf8mb4;

USE SmartFireDB;

CREATE TABLE IF NOT EXISTS Incidents (
    IncidentId      BIGINT AUTO_INCREMENT PRIMARY KEY,
    DeviceId        VARCHAR(20)     NOT NULL,
    StartedAt       DATETIME        NOT NULL,
    LastAlertAt     DATETIME        NOT NULL,
    MaxSeverity     VARCHAR(20)     NOT NULL DEFAULT 'Medium',
    AlertCount      INT             NOT NULL DEFAULT 1,
    Status          VARCHAR(10)     NOT NULL DEFAULT 'Open',
    Resolution      VARCHAR(20)     NULL,
    ClosingNote     VARCHAR(500)    NULL,
    ClosedByUserId  INT             NULL,
    ClosedAt        DATETIME        NULL,
    NotifiedAt      DATETIME        NULL,
    EscalatedAt     DATETIME        NULL,
    CONSTRAINT FK_Incidents_Devices FOREIGN KEY (DeviceId)
        REFERENCES Devices(DeviceId) ON DELETE CASCADE,
    CONSTRAINT FK_Incidents_ClosedBy FOREIGN KEY (ClosedByUserId)
        REFERENCES Users(UserId) ON DELETE SET NULL,
    CONSTRAINT CK_Incidents_Status CHECK (Status IN ('Open', 'Closed')),
    CONSTRAINT CK_Incidents_Resolution CHECK (Resolution IN ('Handled', 'FalseAlarm', 'Test')),
    CONSTRAINT CK_Incidents_Severity CHECK (MaxSeverity IN ('Low', 'Medium', 'High')),
    INDEX IX_Incidents_Device_Status (DeviceId, Status, LastAlertAt DESC),
    INDEX IX_Incidents_Status_Time (Status, StartedAt DESC)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS IncidentSteps (
    StepId          BIGINT AUTO_INCREMENT PRIMARY KEY,
    IncidentId      BIGINT          NOT NULL,
    Step            VARCHAR(20)     NOT NULL,
    Note            VARCHAR(500)    NULL,
    UserId          INT             NULL,
    UserName        VARCHAR(100)    NOT NULL,
    CreatedAt       DATETIME        NOT NULL,
    CONSTRAINT FK_IncidentSteps_Incidents FOREIGN KEY (IncidentId)
        REFERENCES Incidents(IncidentId) ON DELETE CASCADE,
    CONSTRAINT FK_IncidentSteps_Users FOREIGN KEY (UserId)
        REFERENCES Users(UserId) ON DELETE SET NULL,
    INDEX IX_IncidentSteps_Incident (IncidentId, CreatedAt)
) ENGINE=InnoDB;

SET @sql := IF(
    (SELECT COUNT(*) FROM information_schema.COLUMNS
     WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'AlertHistory' AND COLUMN_NAME = 'IncidentId') = 0,
    'ALTER TABLE AlertHistory
        ADD COLUMN IncidentId BIGINT NULL AFTER ResolvedAt,
        ADD INDEX IX_AlertHistory_Incident (IncidentId),
        ADD CONSTRAINT FK_AlertHistory_Incidents FOREIGN KEY (IncidentId)
            REFERENCES Incidents(IncidentId) ON DELETE SET NULL',
    'SELECT ''AlertHistory.IncidentId đã có, bỏ qua'' AS ThongBao');
PREPARE stmt FROM @sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

SET @sql := IF(
    (SELECT COUNT(*) FROM information_schema.COLUMNS
     WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Users' AND COLUMN_NAME = 'TelegramChatId') = 0,
    'ALTER TABLE Users ADD COLUMN TelegramChatId VARCHAR(32) NULL AFTER Email',
    'SELECT ''Users.TelegramChatId đã có, bỏ qua'' AS ThongBao');
PREPARE stmt FROM @sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

-- Kiểm tra nhanh:
-- SELECT * FROM Incidents ORDER BY IncidentId DESC LIMIT 5;
