"""Offline launch tests, no live services. Constant time and space."""
from unittest import TestCase
from unittest.mock import patch
import research_service as service


class StartupTests(TestCase):
    def test_warm(self) -> None:
        """Existing library must be reused."""
        with patch.object(service,"is_ready",return_value=True), patch.object(service,"launch_library") as launch:
            self.assertEqual(service.ensure_research(),"reused")
            launch.assert_not_called()

    def test_cold(self) -> None:
        """Spawn once, rechecking health after acquiring the startup guard."""
        with (patch.object(service,"is_ready",side_effect=[False,False,True]),
              patch.object(service,"has_worker",return_value=False),
              patch.object(service,"launch_library") as launch,
              patch.object(service.Path,"is_file",return_value=True),
              patch.object(service.socket,"socket")):
            self.assertEqual(service.ensure_research(),"started")
            launch.assert_called_once()
