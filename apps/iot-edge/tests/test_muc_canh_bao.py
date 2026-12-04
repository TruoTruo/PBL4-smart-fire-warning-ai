# Kiem thu luat muc canh bao (sensor fusion) cua fire_logic.py
import itertools
from types import SimpleNamespace

import pytest

import fire_logic as fl


@pytest.mark.parametrize("co_lua,co_khoi,nhiet_cao,lua_rat_chac",
                         list(itertools.product([False, True], repeat=4)))
def test_muc_canh_bao_bang_chan_tri(co_lua, co_khoi, nhiet_cao, lua_rat_chac):
    so_tin_hieu = int(co_lua) + int(co_khoi) + int(nhiet_cao)
    if so_tin_hieu >= 2 or lua_rat_chac:
        mong_doi = 2
    elif so_tin_hieu == 1:
        mong_doi = 1
    else:
        mong_doi = 0
    assert fl.muc_canh_bao(co_lua, co_khoi, nhiet_cao, lua_rat_chac) == mong_doi


def test_muc_canh_bao_cac_truong_hop_chinh():
    assert fl.muc_canh_bao(False, False, False, False) == 0
    assert fl.muc_canh_bao(True, False, False, False) == 1
    assert fl.muc_canh_bao(False, True, False, False) == 1
    assert fl.muc_canh_bao(False, False, True, False) == 1
    assert fl.muc_canh_bao(True, True, False, False) == 2
    assert fl.muc_canh_bao(True, False, True, False) == 2
    assert fl.muc_canh_bao(False, True, True, False) == 2
    assert fl.muc_canh_bao(False, False, False, True) == 2   # "lua rat chac" mot minh van muc 2


def _co(co_lua=False, khoi_camera=False, khoi_mq2=False, nhiet_cao=False, lua_rat_chac=False):
    return SimpleNamespace(co_lua=co_lua, khoi_camera=khoi_camera, khoi_mq2=khoi_mq2,
                           co_khoi=khoi_mq2 or khoi_camera, nhiet_cao=nhiet_cao, lua_rat_chac=lua_rat_chac)


def test_camera_thay_ca_lua_lan_khoi_chi_la_mot_phieu():
    assert fl.muc_tu_co(_co(co_lua=True, khoi_camera=True)) == 1


def test_camera_cong_mq2_la_muc_2():
    assert fl.muc_tu_co(_co(co_lua=True, khoi_mq2=True)) == 2
    assert fl.muc_tu_co(_co(khoi_camera=True, khoi_mq2=True)) == 2


def test_camera_cong_nhiet_cao_la_muc_2():
    assert fl.muc_tu_co(_co(co_lua=True, nhiet_cao=True)) == 2
    assert fl.muc_tu_co(_co(khoi_camera=True, nhiet_cao=True)) == 2


def test_mq2_cong_nhiet_cao_khong_can_camera():
    assert fl.muc_tu_co(_co(khoi_mq2=True, nhiet_cao=True)) == 2


def test_tung_cam_bien_mot_minh_la_muc_1():
    assert fl.muc_tu_co(_co(khoi_mq2=True)) == 1
    assert fl.muc_tu_co(_co(nhiet_cao=True)) == 1
    assert fl.muc_tu_co(_co(khoi_camera=True)) == 1
    assert fl.muc_tu_co(_co()) == 0


def test_lua_rat_chac_qua_muc_tu_co():
    assert fl.muc_tu_co(_co(co_lua=True, lua_rat_chac=True)) == 2


def test_can_gui_anh():
    # muc 0: khong bao gio gui anh
    assert not fl.can_gui_anh(0, True, 100.0, 0.0)
    # muc tang: gui ngay
    assert fl.can_gui_anh(1, True, 100.0, 99.0)
    # muc giu nguyen: chi gui lai sau SNAPSHOT_INTERVAL
    assert not fl.can_gui_anh(2, False, 100.0, 100.0 - fl.SNAPSHOT_INTERVAL + 0.1)
    assert fl.can_gui_anh(2, False, 100.0, 100.0 - fl.SNAPSHOT_INTERVAL)
