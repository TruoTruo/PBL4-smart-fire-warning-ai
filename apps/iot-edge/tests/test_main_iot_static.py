# main_iot.py can lgpio/camera/YOLO nen khong import duoc tren may CI.
# Kiem tra tinh: cu phap dung, moi ten lay tu fire_logic deu ton tai, khong dinh nghia lai logic.
import ast
import os

import fire_logic as fl

MAIN_IOT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "main_iot.py")


def _cay():
    with open(MAIN_IOT, encoding="utf-8") as f:
        return ast.parse(f.read(), filename=MAIN_IOT)


def test_ten_import_tu_fire_logic_deu_ton_tai():
    ten = [a.name for n in ast.walk(_cay())
           if isinstance(n, ast.ImportFrom) and n.module == "fire_logic" for a in n.names]
    assert ten, "main_iot.py phai import logic tu fire_logic"
    thieu = [t for t in ten if not hasattr(fl, t)]
    assert not thieu


def test_main_iot_khong_dinh_nghia_lai_logic_canh_bao():
    ham = {n.name for n in _cay().body if isinstance(n, ast.FunctionDef)}
    trung = ham & {"muc_canh_bao", "muc_tu_co", "doc_co", "cap_nhat_ai", "tao_payload", "tao_trang_thai"}
    assert not trung


def test_main_iot_goi_tao_payload_kem_device_id():
    goi = [n for n in ast.walk(_cay()) if isinstance(n, ast.Call)
           and isinstance(n.func, ast.Name) and n.func.id == "tao_payload"]
    assert goi
    for g in goi:
        assert isinstance(g.args[0], ast.Name) and g.args[0].id == "DEVICE_ID"
