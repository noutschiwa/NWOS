from __future__ import annotations

from dataclasses import dataclass
from enum import Enum
import math


class DeviceFormFactor(str, Enum):
    PC = "pc"
    LAPTOP = "laptop"
    TABLET = "tablet"
    PHONE = "phone"


@dataclass(frozen=True, slots=True)
class DeviceProfile:
    form_factor: DeviceFormFactor
    available_width: float
    has_touch: bool
    has_battery: bool

    @property
    def is_compact(self) -> bool:
        return self.form_factor in (DeviceFormFactor.TABLET, DeviceFormFactor.PHONE)


def classify_device(
    available_width: float,
    has_touch: bool,
    is_tablet_mode: bool,
    has_battery: bool,
) -> DeviceProfile:
    if not isinstance(available_width, (int, float)) or isinstance(available_width, bool):
        raise TypeError("available_width must be a number")
    if not math.isfinite(available_width) or available_width <= 0:
        raise ValueError("available_width must be a finite positive number")
    if any(type(value) is not bool for value in (has_touch, is_tablet_mode, has_battery)):
        raise TypeError("device capabilities must be booleans")

    if has_touch and available_width <= 600:
        form_factor = DeviceFormFactor.PHONE
    elif has_touch and (is_tablet_mode or available_width <= 1200):
        form_factor = DeviceFormFactor.TABLET
    elif has_battery:
        form_factor = DeviceFormFactor.LAPTOP
    else:
        form_factor = DeviceFormFactor.PC

    return DeviceProfile(form_factor, available_width, has_touch, has_battery)
