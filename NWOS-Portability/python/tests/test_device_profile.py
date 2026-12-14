import unittest

from nwos_portable import DeviceFormFactor, classify_device


class DeviceProfileTests(unittest.TestCase):
    def test_classifies_pc_laptop_tablet_and_phone(self) -> None:
        cases = (
            (1920, False, False, False, DeviceFormFactor.PC),
            (1440, False, False, True, DeviceFormFactor.LAPTOP),
            (1024, True, False, True, DeviceFormFactor.TABLET),
            (600, True, False, True, DeviceFormFactor.PHONE),
        )
        for width, touch, tablet_mode, battery, expected in cases:
            with self.subTest(width=width, expected=expected):
                self.assertEqual(
                    expected,
                    classify_device(width, touch, tablet_mode, battery).form_factor,
                )

    def test_tablet_mode_uses_compact_profile_on_wide_touch_screen(self) -> None:
        profile = classify_device(1440, True, True, True)

        self.assertEqual(DeviceFormFactor.TABLET, profile.form_factor)
        self.assertTrue(profile.is_compact)

    def test_rejects_invalid_width_and_capabilities(self) -> None:
        for width in (0, -1, float("nan"), float("inf")):
            with self.subTest(width=width), self.assertRaises(ValueError):
                classify_device(width, True, False, True)
        with self.assertRaises(TypeError):
            classify_device(800, 1, False, True)


if __name__ == "__main__":
    unittest.main()
