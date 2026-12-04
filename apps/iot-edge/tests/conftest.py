# Cho phep "import fire_logic" khi chay: python -m pytest apps/iot-edge/tests -q (tu goc repo)
import os
import sys

IOT_EDGE_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if IOT_EDGE_DIR not in sys.path:
    sys.path.insert(0, IOT_EDGE_DIR)
