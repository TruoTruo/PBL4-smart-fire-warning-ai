# ==========================================
# LOGIC CANH BAO CUA main_iot.py (HAM THUAN, KHONG DUNG PHAN CUNG)
# ==========================================
# Tach rieng khoi main_iot.py de chay thu / kiem thu tren may tinh thuong (khong can
# lgpio, camera, YOLO, MQTT): python -m pytest apps/iot-edge/tests -q
# Cac nguong canh bao (nhiet, so khung xac nhan, thoi gian giu co...) sua o day.
import json
from types import SimpleNamespace

# --- Logic canh bao ---
NGUONG_NHIET_CAO = 45        # do C: tren muc nay tinh la "nhiet cao"
FRAMES_XAC_NHAN = 5          # so lan YOLO LIEN TIEP phai thay lua (hoac khoi) moi tinh la that
GIU_LUA_GIAY = 3             # giu co lua them bao nhieu giay
GIU_KHOI_CAMERA_GIAY = 3     # giu co khoi do camera thay them bao nhieu giay
GIU_KHOI_GIAY = 6            # giu co khoi MQ-2 them bao nhieu giay (MQ-2 nhay chap chon)
DHT_STALE_GIAY = 10          # so do DHT11 cu hon muc nay thi coi nhu khong co du lieu
MUC_KHOI_STALE_GIAY = 5      # so do MQ-2 qua ADC cu hon muc nay thi gui null
AI_MOI_GIAY = 1.0            # giay: ket qua YOLO cu hon muc nay thi khong tinh "lua rat chac"
SNAPSHOT_INTERVAL = 10       # giay: dang canh bao thi gui lai anh toi da 1 lan / khoang nay
LOP_LUA = ("fire",)          # ten lop trong model.names (best.pt: 0 = smoke, 1 = fire)
LOP_KHOI = ("smoke",)

# Duong "lua rat chac" (cho truong hop cam bien dat xa cho chay)
CHO_PHEP_LUA_DON_LE = True   # True: lua dung 1 minh van len muc 2 neu rat tin cay va keo dai
CONF_RAT_CAO = 85            # % do tin cay
THOI_GIAN_LUA_RAT_CHAC = 5   # giay lien tuc

# --- MQ-2 qua ADC ADS1115 (khong bat buoc, bat bang bien moi truong MQ2_ADC=ads1115) ---
ADC_KENH_MAC_DINH = 0        # kenh A0 cua ADS1115
ADC_DIA_CHI_MAC_DINH = 0x48  # chan ADDR noi GND
ADC_DAY_THANG_MAC_DINH = 3.3  # V o chan ADC ung voi 100 % (MQ-2 5 V qua cau chia ~2/3)


def tao_trang_thai():
    return SimpleNamespace(
        # ket qua AI (do luong YOLO cap nhat)
        fire_streak=0,
        last_fire_time=0.0,
        last_ai_conf=0.0,
        high_conf_since=None,
        smoke_streak=0,
        last_smoke_cam_time=0.0,
        boxes=[],
        boxes_time=0.0,
        # anh bang chung da ve khung YOLO luc xac nhan lua / khoi
        evidence_img=None,
        evidence_time=0.0,
        # so do DHT11 (do luong DHT cap nhat)
        temperature=None,
        humidity=None,
        dht_time=0.0,
        # muc khoi % tu MQ-2 qua ADS1115 (chi co khi bat MQ2_ADC, con lai luon None)
        muc_khoi=None,
        muc_khoi_time=0.0,
        # tat coi tu xa (lenh tu web): coi im toi coi_tat_den (time.time()), muc_luc_tat = muc luc nhan lenh
        muc_hien_tai=0,
        coi_tat_den=None,
        muc_luc_tat=0,
    )


def ten_lop(names, k):
    try:
        return str(names[k])
    except (KeyError, IndexError, TypeError):
        return str(k)


def loai_lop(names, k):
    """'lua', 'khoi' hoac None, tra theo model.names (khong co dinh so lop)."""
    ten = ten_lop(names, k).strip().lower()
    if ten in LOP_LUA:
        return "lua"
    if ten in LOP_KHOI:
        return "khoi"
    return None


def cap_nhat_ai(st, boxes, now, anh=None):
    """Cap nhat chuoi lua / khoi tu 1 lan chay YOLO. Goi khi da giu state_lock.
    boxes: (x1, y1, x2, y2, nhan, k, loai, conf%)"""
    fire_confs = [b[7] for b in boxes if b[6] == "lua"]
    co_box_khoi = any(b[6] == "khoi" for b in boxes)
    xac_nhan = False

    st.boxes = boxes
    st.boxes_time = now

    if fire_confs:
        fire_conf = max(fire_confs)
        st.fire_streak += 1
        if st.fire_streak >= FRAMES_XAC_NHAN:
            st.last_fire_time = now
            st.last_ai_conf = fire_conf
            xac_nhan = True
        if fire_conf >= CONF_RAT_CAO:
            if st.high_conf_since is None:
                st.high_conf_since = now
        else:
            st.high_conf_since = None
    else:
        st.fire_streak = 0
        st.high_conf_since = None

    if co_box_khoi:
        st.smoke_streak += 1
        if st.smoke_streak >= FRAMES_XAC_NHAN:
            st.last_smoke_cam_time = now
            xac_nhan = True
    else:
        st.smoke_streak = 0

    if xac_nhan and anh is not None:
        st.evidence_img = anh
        st.evidence_time = now


def xoa_co_camera(st):
    """Mat camera: bo het co lua / khoi cua camera va bo dem lua rat chac."""
    st.fire_streak = 0
    st.smoke_streak = 0
    st.last_fire_time = 0.0
    st.last_smoke_cam_time = 0.0
    st.high_conf_since = None
    st.boxes = []


def muc_khoi_moi(st, now):
    """Muc khoi % gan nhat tu ADC, None neu khong co ADC hoac so do da cu."""
    if st.muc_khoi is None or now - st.muc_khoi_time > MUC_KHOI_STALE_GIAY:
        return None
    return st.muc_khoi


def doc_co(st, now, last_mq2_time, camera_ok):
    """Lay cac co canh bao tai thoi diem now. Goi khi da giu state_lock."""
    if not camera_ok:
        xoa_co_camera(st)
    elif now - st.boxes_time >= AI_MOI_GIAY:
        st.high_conf_since = None   # YOLO khong co ket qua moi -> dem lai tu dau

    if now - st.dht_time <= DHT_STALE_GIAY:
        temperature, humidity = st.temperature, st.humidity
    else:
        temperature, humidity = None, None

    co_lua = (now - st.last_fire_time) < GIU_LUA_GIAY
    khoi_camera = (now - st.last_smoke_cam_time) < GIU_KHOI_CAMERA_GIAY
    khoi_mq2 = (now - last_mq2_time) < GIU_KHOI_GIAY
    nhiet_cao = temperature is not None and temperature > NGUONG_NHIET_CAO
    lua_rat_chac = (CHO_PHEP_LUA_DON_LE
                    and st.high_conf_since is not None
                    and (now - st.boxes_time) < AI_MOI_GIAY
                    and (now - st.high_conf_since) >= THOI_GIAN_LUA_RAT_CHAC)

    return SimpleNamespace(
        co_lua=co_lua,
        khoi_camera=khoi_camera,
        khoi_mq2=khoi_mq2,
        co_khoi=khoi_mq2 or khoi_camera,   # khoi = MQ-2 HOAC camera
        nhiet_cao=nhiet_cao,
        lua_rat_chac=lua_rat_chac,
        temperature=temperature,
        humidity=humidity,
        ai_conf=st.last_ai_conf,
        muc_khoi=muc_khoi_moi(st, now),
    )


def muc_canh_bao(co_lua, co_khoi, nhiet_cao, lua_rat_chac):
    """LOGIC CANH BAO DA CAP DO (SENSOR FUSION): 0 binh thuong, 1 canh bao som, 2 bao chay."""
    so_tin_hieu = int(co_lua) + int(co_khoi) + int(nhiet_cao)
    if so_tin_hieu >= 2 or lua_rat_chac:
        return 2
    if so_tin_hieu == 1:
        return 1
    return 0


def muc_tu_co(co):
    """Moi cam bien chi duoc 1 phieu: camera (lua HOAC khoi camera), MQ-2, DHT11.
    Camera thay ca lua lan khoi van chi la 1 tin hieu -> muon len muc 2 phai co them
    MQ-2 hoac nhiet cao, tru duong "lua rat chac"."""
    return muc_canh_bao(co.co_lua or co.khoi_camera, co.khoi_mq2, co.nhiet_cao, co.lua_rat_chac)


def can_gui_anh(muc_do, tang_muc, now, last_snapshot_time):
    return muc_do > 0 and (tang_muc or now - last_snapshot_time >= SNAPSHOT_INTERVAL)


def tao_payload(device_id, co, muc_do, camera_ok, snapshot_b64=None):
    muc_khoi = getattr(co, "muc_khoi", None)
    return {
        "device_id": device_id,
        "nhiet_do": co.temperature,
        "do_am": co.humidity,
        "co_khoi": int(co.co_khoi),
        "co_lua": int(co.co_lua),
        "muc_do": muc_do,
        "confidence": round(co.ai_conf, 2) if co.co_lua else None,
        "snapshot": snapshot_b64,
        "khoi_camera": int(co.khoi_camera),
        "camera_ok": bool(camera_ok),
        # % khoi MQ-2 qua ADS1115, subscriber ghi vao EnvironmentLogs.SmokeLevel; null neu chi doc chan DO
        "muc_khoi": round(muc_khoi, 1) if muc_khoi is not None else None,
    }


def in_muc(muc_do, co):
    nhiet_text = f"{co.temperature}C" if co.temperature is not None else "N/A"
    muc_khoi = getattr(co, "muc_khoi", None)
    khoi_adc_text = f" | MQ-2: {muc_khoi:.0f}%" if muc_khoi is not None else ""
    if muc_do == 2:
        print(f"[MUC 2] BAO CHAY KHAN CAP! (Lua: {int(co.co_lua)} | Khoi: {int(co.co_khoi)} | "
              f"Khoi camera: {int(co.khoi_camera)} | Nhiet: {nhiet_text} | Lua rat chac: {int(co.lua_rat_chac)}"
              f"{khoi_adc_text})")
    elif muc_do == 1:
        print(f"[MUC 1] Canh bao som! (Lua: {int(co.co_lua)} | Khoi: {int(co.co_khoi)} | "
              f"Khoi camera: {int(co.khoi_camera)} | Nhiet: {nhiet_text}{khoi_adc_text})")
    else:
        do_am_text = f"{co.humidity}%" if co.humidity is not None else "N/A"
        print(f"[MUC 0] Binh thuong: Nhiet do {nhiet_text}, Do am {do_am_text}{khoi_adc_text}")


# ==========================================
# MQ-2 QUA ADS1115: DOC CAU HINH + DOI DIEN AP RA %
# ==========================================
def _so_thuc(env, ten):
    gia_tri = env.get(ten, "").strip()
    if gia_tri == "":
        return None
    try:
        return float(gia_tri)
    except ValueError:
        raise ValueError(f"{ten}={gia_tri!r} khong phai so")


def doc_cau_hinh_adc(env):
    """Doc cau hinh ADC tu bien moi truong (dict). Tra (cau_hinh hoac None, thong_bao hoac None).
    None = khong dung ADC, chay nhu cu (chi chan DO, muc khoi null)."""
    loai = env.get("MQ2_ADC", "").strip().lower()
    if loai in ("", "0", "none", "off", "khong"):
        return None, None
    if loai != "ads1115":
        return None, f"[MQ-2] MQ2_ADC={loai!r} khong ho tro (chi co 'ads1115'), chi doc chan DO."
    try:
        kenh_txt = env.get("MQ2_ADC_CHANNEL", "").strip()
        kenh = int(kenh_txt) if kenh_txt else ADC_KENH_MAC_DINH
        dia_chi_txt = env.get("MQ2_ADC_ADDR", "").strip()
        dia_chi = int(dia_chi_txt, 0) if dia_chi_txt else ADC_DIA_CHI_MAC_DINH
        nen = _so_thuc(env, "MQ2_ADC_BASELINE_V")
        day = _so_thuc(env, "MQ2_ADC_FULL_V")
        day = ADC_DAY_THANG_MAC_DINH if day is None else day
        nguong = _so_thuc(env, "MQ2_ADC_THRESHOLD")
    except ValueError as error:
        return None, f"[MQ-2] Cau hinh ADC sai ({error}), chi doc chan DO."
    if kenh not in (0, 1, 2, 3):
        return None, f"[MQ-2] MQ2_ADC_CHANNEL={kenh} phai la 0..3, chi doc chan DO."
    if nen is not None and nen >= day:
        return None, f"[MQ-2] MQ2_ADC_BASELINE_V={nen} phai nho hon MQ2_ADC_FULL_V={day}, chi doc chan DO."
    if nguong is not None and not (0 < nguong <= 100):
        return None, f"[MQ-2] MQ2_ADC_THRESHOLD={nguong} phai trong khoang (0, 100], chi doc chan DO."
    return SimpleNamespace(kenh=kenh, dia_chi=dia_chi, nen_v=nen, day_v=day, nguong=nguong), None


def phan_tram_khoi(volt, nen_v, day_v):
    """Dien ap o chan ADC -> % khoi (0..100). nen_v: dien ap khi khong khi sach (0 %),
    day_v: dien ap ung voi 100 %."""
    if day_v <= nen_v:
        return 0.0
    phan_tram = (volt - nen_v) / (day_v - nen_v) * 100.0
    return max(0.0, min(100.0, phan_tram))


def khoi_adc_vuot_nguong(muc_khoi, nguong):
    """True neu muc khoi ADC dat nguong (tinh nhu MQ-2 bao khoi, song song voi chan DO).
    Khong dat nguong (None) hoac khong co so do -> False."""
    return nguong is not None and muc_khoi is not None and muc_khoi >= nguong


# ==========================================
# TAT COI TU XA (lenh tu web qua MQTT firealert/command/<DEVICE_ID>)
# ==========================================
# Lenh: {"lenh": "tat_coi", "phut": 10, "nguoi": "...", "luc": "..."}
# Coi im toi het "phut" phut, NHUNG tu keu lai ngay neu muc canh bao tang cao hon muc luc tat.
TAT_COI_PHUT_TOI_DA = 60


def doc_lenh(raw):
    """Giai ma lenh tu web. Tra (lenh, None) neu hop le, (None, ly_do) neu bo qua.
    lenh: SimpleNamespace(lenh, phut, nguoi, luc)."""
    try:
        if isinstance(raw, (bytes, bytearray)):
            raw = raw.decode("utf-8")
        data = json.loads(raw)
    except (UnicodeDecodeError, ValueError):
        return None, "JSON sai"
    if not isinstance(data, dict):
        return None, "JSON khong phai object"
    lenh = data.get("lenh")
    if lenh != "tat_coi":
        return None, f"lenh khong ho tro: {lenh!r}"
    phut = data.get("phut", 10)
    if isinstance(phut, bool) or not isinstance(phut, (int, float)) or phut != int(phut):
        return None, f"phut khong hop le: {phut!r}"
    phut = int(phut)
    if not (1 <= phut <= TAT_COI_PHUT_TOI_DA):
        return None, f"phut phai trong 1..{TAT_COI_PHUT_TOI_DA}: {phut}"
    nguoi = data.get("nguoi")
    luc = data.get("luc")
    return SimpleNamespace(lenh=lenh, phut=phut,
                           nguoi=str(nguoi) if nguoi is not None else "",
                           luc=str(luc) if luc is not None else ""), None


def bat_dau_tat_coi(muc, phut, now):
    """Nhan lenh tat coi khi dang o muc `muc`. Tra (tat_den, muc_luc_tat), hoac None neu muc 0
    (khong co gi de tat, bo qua lenh)."""
    if muc <= 0:
        return None
    return now + phut * 60, muc


def ly_do_het_tat_coi(muc, tat_den, muc_luc_tat, now):
    """None neu chua tat hoac van dang tat; 'het_gio' khi qua tat_den; 'muc_tang' khi muc canh bao
    tang cao hon muc luc tat (coi phai keu lai ngay); 'muc_ve_0' khi het canh bao (cac co da het
    thoi gian giu), de mot dam chay moi sau do khong bi lenh tat cu lam im coi."""
    if tat_den is None:
        return None
    if muc > muc_luc_tat:
        return "muc_tang"
    if muc <= 0:
        return "muc_ve_0"
    if now >= tat_den:
        return "het_gio"
    return None


def coi_duoc_keu(muc, tat_den, muc_luc_tat, now):
    """False khi muc 0 hoac coi dang bi tat tu xa (chua het gio, muc chua tang); True con lai.
    Chi gate coi: main_iot.py van chi hu coi o muc 2."""
    if muc <= 0:
        return False
    if tat_den is None:
        return True
    return ly_do_het_tat_coi(muc, tat_den, muc_luc_tat, now) is not None
