# Kiem thu xac nhan lua/khoi tu YOLO (cap_nhat_ai), giu co va duong "lua rat chac" (doc_co)
import pytest

import fire_logic as fl

NAMES = {0: "smoke", 1: "fire"}   # giong best.pt


def box_lua(conf=90.0):
    return (0, 0, 10, 10, f"fire {conf / 100:.2f}", 1, "lua", conf)


def box_khoi(conf=80.0):
    return (0, 0, 10, 10, f"smoke {conf / 100:.2f}", 0, "khoi", conf)


def chay_yolo(st, boxes_moi_lan, t0, so_lan, buoc=0.125, anh=None):
    """Gia lap YOLO chay so_lan lan (mac dinh 8 lan/giay). Tra thoi diem lan cuoi."""
    t = t0
    for i in range(so_lan):
        t = t0 + i * buoc
        fl.cap_nhat_ai(st, list(boxes_moi_lan), t, anh)
    return t


# ---------- ten lop ----------
def test_loai_lop_theo_ten():
    assert fl.loai_lop(NAMES, 1) == "lua"
    assert fl.loai_lop(NAMES, 0) == "khoi"
    assert fl.loai_lop(["smoke", "fire"], 1) == "lua"
    assert fl.loai_lop({0: " Fire "}, 0) == "lua"      # bo khoang trang, khong phan biet hoa thuong
    assert fl.loai_lop({0: "person"}, 0) is None


def test_ten_lop_thieu_thi_tra_so():
    assert fl.ten_lop(NAMES, 5) == "5"
    assert fl.ten_lop(["smoke"], 3) == "3"
    assert fl.ten_lop(None, 2) == "2"
    assert fl.loai_lop(NAMES, 7) is None


# ---------- cap_nhat_ai: xac nhan sau FRAMES_XAC_NHAN lan lien tiep ----------
def test_lua_chi_xac_nhan_sau_du_so_lan_lien_tiep():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_lua(80)], 100.0, fl.FRAMES_XAC_NHAN - 1)
    assert st.fire_streak == fl.FRAMES_XAC_NHAN - 1
    assert st.last_fire_time == 0.0
    fl.cap_nhat_ai(st, [box_lua(80)], t + 0.125)
    assert st.last_fire_time == t + 0.125
    assert st.last_ai_conf == 80


def test_mat_mot_khung_thi_dem_lai_tu_dau():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_lua()], 100.0, fl.FRAMES_XAC_NHAN - 1)
    fl.cap_nhat_ai(st, [], t + 0.125)
    assert st.fire_streak == 0
    chay_yolo(st, [box_lua()], t + 0.25, fl.FRAMES_XAC_NHAN - 1)
    assert st.last_fire_time == 0.0


def test_conf_lay_box_lua_cao_nhat():
    st = fl.tao_trang_thai()
    chay_yolo(st, [box_lua(72), box_lua(91), box_khoi(99)], 100.0, fl.FRAMES_XAC_NHAN)
    assert st.last_ai_conf == 91


def test_khoi_camera_xac_nhan_rieng_va_khong_tinh_la_lua():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_khoi()], 100.0, fl.FRAMES_XAC_NHAN)
    assert st.last_smoke_cam_time == t
    assert st.last_fire_time == 0.0
    assert st.fire_streak == 0


def test_anh_bang_chung_chi_luu_khi_xac_nhan():
    st = fl.tao_trang_thai()
    chay_yolo(st, [box_lua()], 100.0, fl.FRAMES_XAC_NHAN - 1, anh="anh-som")
    assert st.evidence_img is None
    t = chay_yolo(st, [box_lua()], 101.0, 1, anh="anh-xac-nhan")
    assert st.evidence_img == "anh-xac-nhan"
    assert st.evidence_time == t


def test_high_conf_since_bat_va_reset():
    st = fl.tao_trang_thai()
    fl.cap_nhat_ai(st, [box_lua(fl.CONF_RAT_CAO)], 100.0)
    assert st.high_conf_since == 100.0
    fl.cap_nhat_ai(st, [box_lua(fl.CONF_RAT_CAO + 5)], 100.5)
    assert st.high_conf_since == 100.0          # giu moc bat dau
    fl.cap_nhat_ai(st, [box_lua(fl.CONF_RAT_CAO - 1)], 101.0)
    assert st.high_conf_since is None           # conf tut duoi nguong
    fl.cap_nhat_ai(st, [box_lua(95)], 101.5)
    fl.cap_nhat_ai(st, [], 102.0)
    assert st.high_conf_since is None           # mat lua


# ---------- doc_co: giu co, DHT cu, mat camera ----------
def test_trang_thai_ban_dau_la_muc_0():
    st = fl.tao_trang_thai()
    co = fl.doc_co(st, 1000.0, 0.0, True)
    assert not (co.co_lua or co.khoi_camera or co.khoi_mq2 or co.nhiet_cao or co.lua_rat_chac)
    assert co.temperature is None and co.humidity is None and co.muc_khoi is None
    assert fl.muc_tu_co(co) == 0


def test_giu_co_lua_trong_giu_lua_giay():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_lua()], 100.0, fl.FRAMES_XAC_NHAN)
    assert fl.doc_co(st, t + fl.GIU_LUA_GIAY - 0.01, 0.0, True).co_lua
    assert not fl.doc_co(st, t + fl.GIU_LUA_GIAY, 0.0, True).co_lua


def test_giu_co_khoi_camera():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_khoi()], 100.0, fl.FRAMES_XAC_NHAN)
    co = fl.doc_co(st, t + fl.GIU_KHOI_CAMERA_GIAY - 0.01, 0.0, True)
    assert co.khoi_camera and co.co_khoi and not co.khoi_mq2
    assert not fl.doc_co(st, t + fl.GIU_KHOI_CAMERA_GIAY, 0.0, True).khoi_camera


def test_giu_co_khoi_mq2():
    st = fl.tao_trang_thai()
    co = fl.doc_co(st, 100.0 + fl.GIU_KHOI_GIAY - 0.01, 100.0, True)
    assert co.khoi_mq2 and co.co_khoi
    assert fl.muc_tu_co(co) == 1
    assert not fl.doc_co(st, 100.0 + fl.GIU_KHOI_GIAY, 100.0, True).khoi_mq2


@pytest.mark.parametrize("nhiet,mong_doi", [(fl.NGUONG_NHIET_CAO, False),
                                            (fl.NGUONG_NHIET_CAO + 0.1, True),
                                            (20, False)])
def test_nhiet_cao_la_lon_hon_nghiem_ngat(nhiet, mong_doi):
    st = fl.tao_trang_thai()
    st.temperature, st.humidity, st.dht_time = nhiet, 50, 100.0
    assert fl.doc_co(st, 101.0, 0.0, True).nhiet_cao is mong_doi


def test_dht_cu_thi_coi_nhu_khong_co():
    st = fl.tao_trang_thai()
    st.temperature, st.humidity, st.dht_time = 60, 40, 100.0
    co = fl.doc_co(st, 100.0 + fl.DHT_STALE_GIAY, 0.0, True)
    assert co.temperature == 60 and co.nhiet_cao
    co = fl.doc_co(st, 100.0 + fl.DHT_STALE_GIAY + 0.01, 0.0, True)
    assert co.temperature is None and co.humidity is None and not co.nhiet_cao


def test_mat_camera_xoa_co_lua_khoi_camera():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_lua(95), box_khoi()], 100.0, fl.FRAMES_XAC_NHAN)
    co = fl.doc_co(st, t + 0.1, 0.0, False)
    assert not co.co_lua and not co.khoi_camera and not co.lua_rat_chac
    assert st.boxes == [] and st.fire_streak == 0 and st.smoke_streak == 0 and st.high_conf_since is None


def test_lua_cong_mq2_len_muc_2():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_lua(75)], 100.0, fl.FRAMES_XAC_NHAN)
    co = fl.doc_co(st, t + 0.1, t, True)
    assert fl.muc_tu_co(co) == 2


# ---------- duong "lua rat chac" ----------
def test_lua_rat_chac_sau_thoi_gian_lien_tuc():
    st = fl.tao_trang_thai()
    buoc = 0.125
    so_lan = int(fl.THOI_GIAN_LUA_RAT_CHAC / buoc) + 1
    t = chay_yolo(st, [box_lua(fl.CONF_RAT_CAO + 5)], 100.0, so_lan, buoc)
    co = fl.doc_co(st, t + 0.01, 0.0, True)
    assert co.lua_rat_chac
    assert fl.muc_tu_co(co) == 2                  # lua dung mot minh van muc 2


def test_lua_rat_chac_chua_du_thoi_gian():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_lua(95)], 100.0, 20)   # ~2.4 s
    co = fl.doc_co(st, t + 0.01, 0.0, True)
    assert co.co_lua and not co.lua_rat_chac
    assert fl.muc_tu_co(co) == 1


def test_lua_conf_thap_khong_bao_gio_rat_chac():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_lua(fl.CONF_RAT_CAO - 1)], 100.0, 80)   # ~10 s
    co = fl.doc_co(st, t + 0.01, 0.0, True)
    assert co.co_lua and not co.lua_rat_chac


def test_yolo_dung_thi_bo_dem_lua_rat_chac_bi_xoa():
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_lua(95)], 100.0, 60)
    co = fl.doc_co(st, t + fl.AI_MOI_GIAY, 0.0, True)
    assert not co.lua_rat_chac
    assert st.high_conf_since is None
    # YOLO chay lai: phai dem lai du THOI_GIAN_LUA_RAT_CHAC tu dau
    t2 = chay_yolo(st, [box_lua(95)], t + 2, 8)
    assert not fl.doc_co(st, t2 + 0.01, 0.0, True).lua_rat_chac


def test_tat_duong_lua_don_le(monkeypatch):
    monkeypatch.setattr(fl, "CHO_PHEP_LUA_DON_LE", False)
    st = fl.tao_trang_thai()
    t = chay_yolo(st, [box_lua(99)], 100.0, 80)
    co = fl.doc_co(st, t + 0.01, 0.0, True)
    assert not co.lua_rat_chac
    assert fl.muc_tu_co(co) == 1
