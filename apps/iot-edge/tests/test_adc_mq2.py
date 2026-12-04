# Kiem thu phan MQ-2 qua ADS1115: doc cau hinh, doi dien ap ra %, nguong khoi
import pytest

import fire_logic as fl


# ---------- doc_cau_hinh_adc ----------
@pytest.mark.parametrize("env", [{}, {"MQ2_ADC": ""}, {"MQ2_ADC": "off"}, {"MQ2_ADC": "0"}])
def test_khong_bat_adc_thi_chay_nhu_cu(env):
    cau_hinh, loi = fl.doc_cau_hinh_adc(env)
    assert cau_hinh is None and loi is None


def test_bat_adc_mac_dinh():
    cau_hinh, loi = fl.doc_cau_hinh_adc({"MQ2_ADC": "ADS1115"})
    assert loi is None
    assert cau_hinh.kenh == 0 and cau_hinh.dia_chi == 0x48
    assert cau_hinh.nen_v is None              # tu hieu chinh luc khoi dong
    assert cau_hinh.day_v == fl.ADC_DAY_THANG_MAC_DINH
    assert cau_hinh.nguong is None             # chi gui so do, khong tinh la khoi


def test_bat_adc_day_du_tuy_chon():
    cau_hinh, loi = fl.doc_cau_hinh_adc({
        "MQ2_ADC": "ads1115", "MQ2_ADC_CHANNEL": "2", "MQ2_ADC_ADDR": "0x49",
        "MQ2_ADC_BASELINE_V": "0.45", "MQ2_ADC_FULL_V": "3.0", "MQ2_ADC_THRESHOLD": "35",
    })
    assert loi is None
    assert (cau_hinh.kenh, cau_hinh.dia_chi, cau_hinh.nen_v, cau_hinh.day_v, cau_hinh.nguong) == \
        (2, 0x49, 0.45, 3.0, 35.0)


@pytest.mark.parametrize("env", [
    {"MQ2_ADC": "mcp3008"},
    {"MQ2_ADC": "ads1115", "MQ2_ADC_CHANNEL": "4"},
    {"MQ2_ADC": "ads1115", "MQ2_ADC_CHANNEL": "a"},
    {"MQ2_ADC": "ads1115", "MQ2_ADC_ADDR": "zz"},
    {"MQ2_ADC": "ads1115", "MQ2_ADC_BASELINE_V": "abc"},
    {"MQ2_ADC": "ads1115", "MQ2_ADC_BASELINE_V": "3.5"},
    {"MQ2_ADC": "ads1115", "MQ2_ADC_THRESHOLD": "0"},
    {"MQ2_ADC": "ads1115", "MQ2_ADC_THRESHOLD": "150"},
])
def test_cau_hinh_sai_thi_quay_ve_chan_do(env):
    cau_hinh, loi = fl.doc_cau_hinh_adc(env)
    assert cau_hinh is None
    assert loi.startswith("[MQ-2]") and "chi doc chan DO" in loi


# ---------- phan_tram_khoi ----------
def test_phan_tram_khoi_tuyen_tinh_va_gioi_han():
    assert fl.phan_tram_khoi(0.5, 0.5, 3.3) == 0.0
    assert fl.phan_tram_khoi(3.3, 0.5, 3.3) == 100.0
    assert fl.phan_tram_khoi(1.9, 0.5, 3.3) == pytest.approx(50.0)
    assert fl.phan_tram_khoi(0.1, 0.5, 3.3) == 0.0      # thap hon khong khi sach -> 0
    assert fl.phan_tram_khoi(4.0, 0.5, 3.3) == 100.0    # vuot thang -> 100
    assert fl.phan_tram_khoi(1.0, 3.3, 3.3) == 0.0      # cau hinh hong khong chia cho 0


# ---------- nguong + so do cu ----------
def test_khoi_adc_vuot_nguong():
    assert fl.khoi_adc_vuot_nguong(40.0, 35.0)
    assert fl.khoi_adc_vuot_nguong(35.0, 35.0)
    assert not fl.khoi_adc_vuot_nguong(34.9, 35.0)
    assert not fl.khoi_adc_vuot_nguong(90.0, None)      # khong dat nguong -> chi gui so do
    assert not fl.khoi_adc_vuot_nguong(None, 35.0)      # khong co so do


def test_muc_khoi_moi_bo_so_do_cu():
    st = fl.tao_trang_thai()
    assert fl.muc_khoi_moi(st, 100.0) is None
    st.muc_khoi, st.muc_khoi_time = 20.0, 100.0
    assert fl.muc_khoi_moi(st, 100.0 + fl.MUC_KHOI_STALE_GIAY) == 20.0
    assert fl.muc_khoi_moi(st, 100.0 + fl.MUC_KHOI_STALE_GIAY + 0.1) is None
    assert fl.doc_co(st, 101.0, 0.0, True).muc_khoi == 20.0


def test_adc_vuot_nguong_tinh_nhu_mq2_bao_khoi():
    # Mo phong dung cach vong lap chinh dung: vuot nguong -> cap nhat last_mq2_time
    st = fl.tao_trang_thai()
    st.muc_khoi, st.muc_khoi_time = 60.0, 100.0
    last_mq2_time = 0.0
    now = 100.2
    if fl.khoi_adc_vuot_nguong(fl.muc_khoi_moi(st, now), 50.0):
        last_mq2_time = now
    co = fl.doc_co(st, now, last_mq2_time, True)
    assert co.khoi_mq2 and fl.muc_tu_co(co) == 1
    p = fl.tao_payload("PI-01", co, fl.muc_tu_co(co), True)
    assert p["co_khoi"] == 1 and p["muc_khoi"] == 60.0
