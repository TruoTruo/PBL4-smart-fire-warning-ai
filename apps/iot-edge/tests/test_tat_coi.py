# Kiem thu tat coi tu xa: giai ma lenh, tat / het gio / muc tang thi keu lai, muc 0
import json

import fire_logic as fl


def test_doc_lenh_hop_le():
    raw = json.dumps({"lenh": "tat_coi", "phut": 10, "nguoi": "Nguyễn Văn A", "luc": "2026-12-10T10:00:00"})
    lenh, loi = fl.doc_lenh(raw.encode("utf-8"))
    assert loi is None
    assert (lenh.lenh, lenh.phut, lenh.nguoi, lenh.luc) == ("tat_coi", 10, "Nguyễn Văn A", "2026-12-10T10:00:00")


def test_doc_lenh_mac_dinh_10_phut():
    lenh, _ = fl.doc_lenh('{"lenh": "tat_coi"}')
    assert lenh.phut == 10


def test_doc_lenh_bo_qua_json_sai_va_lenh_la():
    for raw in (b"\xff\xfe", "khong phai json", "[1, 2]", '{"lenh": "mo_cua"}', "{}",
                '{"lenh": "tat_coi", "phut": 0}', '{"lenh": "tat_coi", "phut": 61}',
                '{"lenh": "tat_coi", "phut": "10"}', '{"lenh": "tat_coi", "phut": true}',
                '{"lenh": "tat_coi", "phut": 2.5}'):
        lenh, loi = fl.doc_lenh(raw)
        assert lenh is None and loi


def test_tat_coi_o_muc_2_thi_coi_im():
    tat_den, muc_luc_tat = fl.bat_dau_tat_coi(2, 10, now=1000.0)
    assert (tat_den, muc_luc_tat) == (1600.0, 2)
    assert fl.coi_duoc_keu(2, tat_den, muc_luc_tat, 1000.0) is False
    assert fl.coi_duoc_keu(2, tat_den, muc_luc_tat, 1599.9) is False
    assert fl.ly_do_het_tat_coi(2, tat_den, muc_luc_tat, 1599.9) is None


def test_het_gio_thi_coi_keu_lai():
    tat_den, muc_luc_tat = fl.bat_dau_tat_coi(2, 5, now=0.0)
    assert fl.ly_do_het_tat_coi(2, tat_den, muc_luc_tat, 300.0) == "het_gio"
    assert fl.coi_duoc_keu(2, tat_den, muc_luc_tat, 300.0) is True


def test_muc_tang_huy_tat_coi_ngay():
    tat_den, muc_luc_tat = fl.bat_dau_tat_coi(1, 30, now=0.0)
    assert fl.coi_duoc_keu(1, tat_den, muc_luc_tat, 10.0) is False
    assert fl.ly_do_het_tat_coi(2, tat_den, muc_luc_tat, 10.0) == "muc_tang"
    assert fl.coi_duoc_keu(2, tat_den, muc_luc_tat, 10.0) is True


def test_muc_giam_van_giu_tat_coi():
    tat_den, muc_luc_tat = fl.bat_dau_tat_coi(2, 10, now=0.0)
    assert fl.ly_do_het_tat_coi(1, tat_den, muc_luc_tat, 60.0) is None
    assert fl.coi_duoc_keu(2, tat_den, muc_luc_tat, 120.0) is False


def test_het_canh_bao_thi_bo_lenh_tat_de_dam_chay_moi_van_keu():
    tat_den, muc_luc_tat = fl.bat_dau_tat_coi(2, 30, now=0.0)
    assert fl.ly_do_het_tat_coi(0, tat_den, muc_luc_tat, 60.0) == "muc_ve_0"
    # sau khi bo lenh (tat_den = None), dam chay moi o muc 2 phai keu
    assert fl.coi_duoc_keu(2, None, 0, 120.0) is True


def test_muc_0_bo_qua_lenh_va_coi_khong_keu():
    assert fl.bat_dau_tat_coi(0, 10, now=0.0) is None
    assert fl.coi_duoc_keu(0, None, 0, 0.0) is False
    assert fl.coi_duoc_keu(0, 600.0, 2, 0.0) is False


def test_chua_tat_thi_coi_keu_binh_thuong():
    assert fl.ly_do_het_tat_coi(2, None, 0, 0.0) is None
    assert fl.coi_duoc_keu(2, None, 0, 0.0) is True
    assert fl.coi_duoc_keu(1, None, 0, 0.0) is True


def test_trang_thai_mac_dinh_chua_tat_coi():
    st = fl.tao_trang_thai()
    assert st.coi_tat_den is None and st.muc_luc_tat == 0 and st.muc_hien_tai == 0
