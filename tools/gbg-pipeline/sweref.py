"""WGS84 <-> SWEREF 99 TM (EPSG:3006), Gauss-Krueger formulas as published by Lantmaeteriet.

No external dependencies, so the pipeline runs on a plain Python install.
"""
import math

import numpy as np

_A = 6378137.0
_F = 1 / 298.257222101  # GRS80
_LON0 = math.radians(15.0)
_K0 = 0.9996
_FN = 0.0
_FE = 500000.0

_E2 = _F * (2 - _F)
_N = _F / (2 - _F)
_AR = _A / (1 + _N) * (1 + _N**2 / 4 + _N**4 / 64)

# forward
_A_ = _E2
_B_ = (5 * _E2**2 - _E2**3) / 6
_C_ = (104 * _E2**3 - 45 * _E2**4) / 120
_D_ = 1237 * _E2**4 / 1260
_B1 = _N / 2 - 2 * _N**2 / 3 + 5 * _N**3 / 16 + 41 * _N**4 / 180
_B2 = 13 * _N**2 / 48 - 3 * _N**3 / 5 + 557 * _N**4 / 1440
_B3 = 61 * _N**3 / 240 - 103 * _N**4 / 140
_B4 = 49561 * _N**4 / 161280

# inverse
_D1 = _N / 2 - 2 * _N**2 / 3 + 37 * _N**3 / 96 - _N**4 / 360
_D2 = _N**2 / 48 + _N**3 / 15 - 437 * _N**4 / 1440
_D3 = 17 * _N**3 / 480 - 37 * _N**4 / 840
_D4 = 4397 * _N**4 / 161280
_AS = _E2 + _E2**2 + _E2**3 + _E2**4
_BS = -(7 * _E2**2 + 17 * _E2**3 + 30 * _E2**4) / 6
_CS = (224 * _E2**3 + 889 * _E2**4) / 120
_DS = -(4279 * _E2**4) / 1260


def to_sweref(lat, lon):
    """Return (northing, easting) in metres."""
    phi = math.radians(lat)
    dl = math.radians(lon) - _LON0
    s = math.sin(phi)
    phis = phi - s * math.cos(phi) * (_A_ + _B_ * s**2 + _C_ * s**4 + _D_ * s**6)
    xi = math.atan2(math.tan(phis), math.cos(dl))
    eta = math.atanh(math.cos(phis) * math.sin(dl))
    x = _K0 * _AR * (xi + _B1 * math.sin(2 * xi) * math.cosh(2 * eta) + _B2 * math.sin(4 * xi) * math.cosh(4 * eta)
                     + _B3 * math.sin(6 * xi) * math.cosh(6 * eta) + _B4 * math.sin(8 * xi) * math.cosh(8 * eta)) + _FN
    y = _K0 * _AR * (eta + _B1 * math.cos(2 * xi) * math.sinh(2 * eta) + _B2 * math.cos(4 * xi) * math.sinh(4 * eta)
                     + _B3 * math.cos(6 * xi) * math.sinh(6 * eta) + _B4 * math.cos(8 * xi) * math.sinh(8 * eta)) + _FE
    return x, y


def to_wgs84(n, e):
    """Inverse of to_sweref. Return (lat, lon) in degrees. Works on floats and numpy arrays."""
    xi = (n - _FN) / (_K0 * _AR)
    eta = (e - _FE) / (_K0 * _AR)
    xp = xi - _D1 * np.sin(2 * xi) * np.cosh(2 * eta) - _D2 * np.sin(4 * xi) * np.cosh(4 * eta) \
        - _D3 * np.sin(6 * xi) * np.cosh(6 * eta) - _D4 * np.sin(8 * xi) * np.cosh(8 * eta)
    ep = eta - _D1 * np.cos(2 * xi) * np.sinh(2 * eta) - _D2 * np.cos(4 * xi) * np.sinh(4 * eta) \
        - _D3 * np.cos(6 * xi) * np.sinh(6 * eta) - _D4 * np.cos(8 * xi) * np.sinh(8 * eta)
    phis = np.arcsin(np.sin(xp) / np.cosh(ep))
    dl = np.arctan2(np.sinh(ep), np.cos(xp))
    s = np.sin(phis)
    phi = phis + s * np.cos(phis) * (_AS + _BS * s**2 + _CS * s**4 + _DS * s**6)
    return np.degrees(phi), np.degrees(_LON0 + dl)
