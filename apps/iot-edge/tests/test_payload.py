# Kiem thu payload MQTT va dong log in ra man hinh
import json
from types import SimpleNamespace

import fire_logic as fl

KHOA_PAYLOAD = {"device_id", "nhiet_do", "do_am", "co_khoi", "co_lua", "muc_do", "confidence",
                "snapshot", "khoi_camera", "camera_ok", "muc_khoi"}


def _co(**kw):
    mac_dinh = dict(co_lua=False, khoi_camera=False, khoi_mq2=False, co_khoi=False, nhiet_cao=False,
                    lua_rat_chac=False, temperature=None, humidity=None, ai_conf=0.0, muc_khoi=None)
    mac_dinh.update(kw)
    return SimpleNamespace(**mac_dinh)


def test_payload_heartbeat_muc_0():
    p = fl.tao_payload("PI-01", _co(), 0, True)
    assert set(p) == KHOA_PAYLOAD
    assert p == {"device_id": "PI-01", "nhiet_do": None, "do_am": None, "co_khoi": 0, "co_lua": 0,
                 "muc_do": 0, "confidence": None, "snapshot": None, "khoi_camera": 0,
                 "camera_ok": True, "muc_khoi": None}
    json.dumps(p)   # phai gui duoc qua MQTT


def test_payload_co_lua_kem_anh():
    co = _co(co_lua=True, co_khoi=True, khoi_camera=True, temperature=31.0, humidity=60.0, ai_conf=88.4567)
    p = fl.tao_payload("PI-02", co, 2, True, "BASE64")
    assert p["device_id"] == "PI-02"
    assert p["co_lua"] == 1 and p["co_khoi"] == 1 and p["khoi_camera"] == 1
    assert p["confidence"] == 88.46
    assert p["snapshot"] == "BASE64"
    assert p["nhiet_do"] == 31.0 and p["do_am"] == 60.0


def test_payload_khong_lua_thi_confidence_null():
    p = fl.tao_payload("PI-01", _co(co_khoi=True, khoi_mq2=True, ai_conf=77.0), 1, False)
    assert p["confidence"] is None
    assert p["camera_ok"] is False
    assert p["co_khoi"] == 1 and p["khoi_camera"] == 0


def test_payload_co_muc_khoi_adc():
    p = fl.tao_payload("PI-01", _co(muc_khoi=42.345), 0, True)
    assert p["muc_khoi"] == 42.3


def test_payload_tu_doc_co_that():
    st = fl.tao_trang_thai()
    st.temperature, st.humidity, st.dht_time = 50.0, 30.0, 100.0
    co = fl.doc_co(st, 101.0, 100.0, True)       # MQ-2 vua bao khoi + nhiet cao
    muc = fl.muc_tu_co(co)
    p = fl.tao_payload("PI-01", co, muc, True)
    assert muc == 2
    assert p["muc_do"] == 2 and p["co_khoi"] == 1 and p["co_lua"] == 0 and p["muc_khoi"] is None
    assert json.loads(json.dumps(p)) == p


def test_in_muc_khong_adc_giu_nguyen_dinh_dang(capsys):
    fl.in_muc(0, _co(temperature=30, humidity=60))
    fl.in_muc(1, _co(co_khoi=True, temperature=30))
    fl.in_muc(2, _co(co_lua=True, co_khoi=True, khoi_camera=True, temperature=31))
    dong = capsys.readouterr().out.splitlines()
    assert dong == [
        "[MUC 0] Binh thuong: Nhiet do 30C, Do am 60%",
        "[MUC 1] Canh bao som! (Lua: 0 | Khoi: 1 | Khoi camera: 0 | Nhiet: 30C)",
        "[MUC 2] BAO CHAY KHAN CAP! (Lua: 1 | Khoi: 1 | Khoi camera: 1 | Nhiet: 31C | Lua rat chac: 0)",
    ]


def test_in_muc_co_adc(capsys):
    fl.in_muc(0, _co(muc_khoi=12.4))
    assert capsys.readouterr().out.strip() == "[MUC 0] Binh thuong: Nhiet do N/A, Do am N/A | MQ-2: 12%"
