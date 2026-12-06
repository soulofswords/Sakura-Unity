from pathlib import Path
import sys
import unittest
from unittest.mock import patch

BACKEND = Path(__file__).resolve().parents[2] / 'Sakura'
SETTINGS = {'computer_control_enabled': True, 'phone_system_access_enabled': True,
            'conversation_mode': 'teacher'}


@unittest.skipUnless((BACKEND / 'assistant_commands.py').is_file(), 'Sakura backend unavailable')
class PhonePcCommands(unittest.TestCase):
    def setUp(self):
        self.enterContext(patch.object(sys, 'path', [str(BACKEND), *sys.path]))
        from assistant_commands import paired_power_or_game, phone_pc_reply
        self.reply = phone_pc_reply
        self.power_or_game = paired_power_or_game

    def test_phone_chat_never_launches_unlisted_apps_or_sends_raw_keys(self):
        with patch('assistant_commands.open_installed_app') as launch, patch('assistant_commands.run_command') as generic:
            for text in ('open cmd.exe', 'launch PowerShell', 'open Windows Terminal', 'press Win+R',
                         'type pwsh', 'open calculator then run cmd', 'agent: run powershell',
                         'launch a renamed shortcut'):
                with self.subTest(text=text):
                    self.assertIn('unavailable', self.reply(text, lambda: SETTINGS))
            launch.assert_not_called()
            generic.assert_not_called()
        self.assertIsNone(self.reply('Hello there', lambda: SETTINGS))

    @unittest.skipUnless(sys.platform == 'win32', 'Windows browser close')
    def test_close_requires_approval_and_only_targets_reviewed_windows(self):
        reviewed = (12, 34, 56, 'chrome.exe')
        new_window = (22, 44, 66, 'chrome.exe')
        with patch('assistant_commands._browser_windows', side_effect=[[reviewed], [reviewed, new_window]]), \
                patch('native_consent.confirm', return_value=True), \
                patch('assistant_commands._post_browser_close', return_value=True) as close:
            self.assertIn('1 browser window', self.reply('close all tabs on my PC', lambda: SETTINGS))
            close.assert_called_once_with(12)
        with patch('assistant_commands._browser_windows', return_value=[reviewed]), \
                patch('native_consent.confirm', return_value=False), \
                patch('assistant_commands._post_browser_close') as close:
            self.assertIn('cancelled', self.reply('close all Chrome tabs', lambda: SETTINGS))
            close.assert_not_called()

    def test_game_chooser_and_named_launch_share_installed_library(self):
        game = {'name':'Fixture Racer', 'store':'steam', 'url':'steam://rungameid/789'}
        with patch('steam_commands.installed_games', return_value=[game]), \
                patch('steam_commands.launch_installed_game', return_value='Launching Fixture Racer.') as launch:
            options=self.power_or_game('open a game for me', lambda: SETTINGS, True, 'fixture-phone')
            self.assertIn('Which game', options)
            self.assertIn('Fixture Racer', options)
            launch.assert_not_called()
            self.assertIsNone(self.power_or_game('Fixture Racer', lambda: SETTINGS, True, 'different-phone'))
            self.assertEqual(self.power_or_game('Fixture Racer', lambda: SETTINGS, True, 'fixture-phone'),
                             'Launching Fixture Racer.')
            self.assertEqual(self.power_or_game('open Fixture Racer', lambda: SETTINGS),
                             'Launching Fixture Racer.')
            self.assertIn('unavailable', self.power_or_game('play powershell', lambda: SETTINGS, True))
            self.assertEqual(launch.call_count, 2)

    @unittest.skipUnless(sys.platform == 'win32', 'Windows shutdown')
    def test_shutdown_uses_native_approval_for_both_surfaces(self):
        for phone in (False, True):
            with self.subTest(phone=phone), patch('native_consent.confirm', return_value=False), \
                    patch('assistant_commands._request_windows_shutdown') as shutdown:
                self.assertEqual(self.power_or_game('shut down my PC', lambda: SETTINGS, phone), 'Shutdown cancelled.')
                shutdown.assert_not_called()
            with self.subTest(phone=phone), patch('native_consent.confirm', return_value=True), \
                    patch('assistant_commands._request_windows_shutdown') as shutdown:
                self.assertIn('30 seconds', self.power_or_game('shut down my PC', lambda: SETTINGS, phone))
                shutdown.assert_called_once()
        with patch('native_consent.confirm') as confirm:
            denied={**SETTINGS, 'phone_system_access_enabled':False}
            self.assertIn('enable phone system tools', self.power_or_game('shut down my PC', lambda: denied, True))
            confirm.assert_not_called()

    def test_installed_game_launch_accepts_launcher_uris_only(self):
        from pathlib import Path
        from steam_commands import launch_installed_game
        steam=Path('steam.exe')
        with patch('steam_commands.sys.platform', 'win32'), \
                patch('steam_commands.steam_executable', return_value=steam), \
                patch('steam_commands.subprocess.Popen') as launch:
            invalid={'name':'Fixture', 'store':'steam', 'url':'file:///cmd.exe'}
            self.assertIn('invalid', launch_installed_game(invalid))
            launch.assert_not_called()
            valid={**invalid, 'url':'steam://rungameid/101'}
            self.assertEqual(launch_installed_game(valid), 'Launching Fixture.')
            launch.assert_called_once_with([str(steam), 'steam://rungameid/101'], shell=False)
