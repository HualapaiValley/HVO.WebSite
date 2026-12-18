"""Offline fixtures for the Pi credential preflight and website Compose overlay."""

import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import tempfile
import unittest

REPO = Path(__file__).resolve().parents[1]
SECRET = "fixture-secret-must-not-appear-in-output"
BINDING = "ApiBearer__LegacySourceOwners__service-account-gateway"
OWNER_ID = "7f22801f-2a7c-4de4-b078-e3395b07520c"


class PiIngestPreflightTests(unittest.TestCase):
    def check_gateway(self, gateway):
        prefix = gateway.upper()
        collector = {"davis": "Station", "eg4": "Eg4", "jkbms": "JkBms", "smartshunt": "SmartShunt"}[gateway]
        oauth_override = ' / ignored comment\r\n edge__ingestauth__mode = "cLiEnTcReDeNtIaLs" '
        static_override = " EDGE__ingestauth__MODE = aPiKeY"
        runtime_cases = {
            "runtime-oauth-missing": ("ApiKey", oauth_override, "static"),
            "runtime-oauth-only": ("ApiKey", oauth_override, "oauth"),
            "runtime-static-missing": ("ClientCredentials", static_override, "oauth"),
            "runtime-static-only": ("ClientCredentials", static_override, "static"),
            "runtime-empty-mode": ("ApiKey", 'edge__ingestauth__mode=""', "static"),
            "runtime-single-quotes": ("ApiKey", "edge__ingestauth__mode='ApiKey'", "static"),
            "runtime-inline-comment": ("ApiKey", "edge__ingestauth__mode=ApiKey # literal", "static"),
            "runtime-duplicate-mode": ("ApiKey", "edge__ingestauth__mode=ApiKey\nEDGE__INGESTAUTH__MODE=ApiKey", "static"),
            "runtime-oauth-filename": ("ClientCredentials", f"eDgE__IngestAuth__ClientSecretFile={SECRET}", "oauth"),
            "runtime-static-filename": ("ApiKey", f"{collector}__CentralApiKeySecret={SECRET}", "static"),
        }
        json_cases = ("default", "oauth-only", "missing", "empty", "blank", "directory", "symlink", "traversal")
        for variant in (*json_cases, *runtime_cases):
            with self.subTest(variant=variant), tempfile.TemporaryDirectory(prefix="pi-ingest-auth-") as scratch:
                root = Path(scratch)
                config_path = root / "gateway.json"
                config = json.loads((REPO / f"deploy/pi-gateways/{gateway}/gateway.json.example").read_text())
                config["Edge"].pop("IngestAuth", None)
                if gateway == "smartshunt":
                    config["SmartShunt"]["Address"] = "AA:BB:CC:DD:EE:FF"
                static_name = "central-ingest-api-key"
                runtime_settings = ""
                if variant in runtime_cases:
                    json_mode, runtime_settings, mounted_credential = runtime_cases[variant]
                    config[collector].pop("CentralApiKeySecret")
                    config[collector]["centralAPIkeySECRET"] = static_name = "mounted-static"
                else:
                    json_mode = "clientcredentials"
                    mounted_credential = "oauth" if variant == "oauth-only" else "static"
                if variant != "default":
                    config["Edge"]["iNgEsTaUtH"] = {
                        "mOdE": json_mode,
                        "clientSECRETfile": "../outside" if variant == "traversal" else "mounted-oauth",
                    }
                config_path.write_text(json.dumps(config))

                secrets = root / "secrets"
                secrets.mkdir()
                for name in ("diagnostics-api-key", "mqtt-username", "mqtt-password",
                             "weather-underground-station-key", "cwop-passcode"):
                    (secrets / name).write_text(SECRET)
                if gateway == "jkbms":
                    for device in config["JkBms"]["Devices"]:
                        if device["Enabled"] and device.get("SettingsPasswordSecret"):
                            (secrets / device["SettingsPasswordSecret"]).write_text("123456")
                if mounted_credential == "static":
                    (secrets / static_name).write_text(SECRET)
                oauth_secret = secrets / "mounted-oauth"
                outside = root / "outside"
                outside.write_text(SECRET)
                if mounted_credential == "oauth" or variant in ("empty", "blank"):
                    oauth_secret.write_text({"empty": "", "blank": " \n"}.get(variant, SECRET))
                if variant == "directory":
                    oauth_secret.mkdir()
                if variant == "symlink":
                    oauth_secret.symlink_to(outside)

                remote = f"/home/fixture/{gateway}"
                env_file = root / ".env"
                execution_marker = root / "runtime-env-executed"
                env_file.write_text(
                    f"{prefix}_CONFIG_FILE={config_path}\n{prefix}_SECRETS_DIRECTORY={secrets}\n"
                    f"{prefix}_REMOTE_CONFIG_FILE={remote}/gateway.json\n"
                    f"{prefix}_REMOTE_SECRETS_DIRECTORY={remote}/secrets\n"
                    f"{prefix}_REMOTE_RUNTIME_DIRECTORY={remote}/runtime\n"
                    "DAVIS_STATION_HOST=192.0.2.10\n"
                    f"FIXTURE_LITERAL=$(touch {execution_marker})\n"
                    f"{runtime_settings}\n"
                )
                result = subprocess.run(
                    ["bash", str(REPO / "scripts/deploy-pi-gateway.sh"), "--dry-run", "--context", "fixture", gateway],
                    env={"PATH": os.environ["PATH"], "HVO_PI_GATEWAY_ENV_FILE": str(env_file)},
                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=15, check=False,
                )
                self.assertFalse(execution_marker.exists(), "Runtime settings were executed as shell code")
                self.assertFalse(SECRET in result.stdout, "Deployment output disclosed a credential")
                if variant in ("default", "oauth-only", "runtime-oauth-only", "runtime-static-only"):
                    self.assertEqual(0, result.returncode, result.stdout)
                    self.assertIn("[dry-run] scp ", result.stdout)
                    self.assertIn("config --quiet", result.stdout)
                else:
                    self.assertNotEqual(0, result.returncode)
                    self.assertIn("ingest credential", result.stdout)
                    self.assertNotIn("[dry-run] ssh ", result.stdout)
                    self.assertNotIn("[dry-run] scp ", result.stdout)
                    self.assertNotIn("[dry-run] docker ", result.stdout)

    def test_davis_preflight(self):
        self.check_gateway("davis")

    def test_eg4_preflight(self):
        self.check_gateway("eg4")

    def test_jkbms_preflight(self):
        self.check_gateway("jkbms")

    def test_smartshunt_preflight(self):
        self.check_gateway("smartshunt")


class WebsiteOverlayTests(unittest.TestCase):
    def test_rollout_config_preserves_reserved_source_binding_and_array_audience(self):
        with tempfile.TemporaryDirectory(prefix="website-ingest-auth-") as scratch:
            root = Path(scratch)
            scripts = root / "scripts"
            deploy = root / "deploy/hvo-docker"
            scripts.mkdir()
            deploy.mkdir(parents=True)
            script = scripts / "deploy-hvo-website.sh"
            shutil.copyfile(REPO / "scripts/deploy-hvo-website.sh", script)
            shutil.copyfile(REPO / "deploy/hvo-docker/docker-compose.yml", deploy / "docker-compose.yml")
            env_file = deploy / ".env"
            env_file.write_text(f"AZURE_CLIENT_SECRET={SECRET}\nKeyVault__Uri=\n")
            overlay = deploy / "docker-compose.override.yml"
            overlay.write_text(
                "services:\n  hvo-website:\n    environment:\n"
                f'      {BINDING}: "{OWNER_ID}"\n'
                "      ApiBearer__ValidAudiences__0: fixture-api\n"
            )
            env = {"PATH": os.environ["PATH"], "HOME": str(root), "TMPDIR": str(root)}
            args = ["bash", str(script), "--dry-run", "--context", "default", "--no-build"]

            def printed_config(extra=()):
                result = subprocess.run(
                    [*args, *extra], env=env, capture_output=True, text=True, timeout=15, check=True,
                )
                self.assertFalse(SECRET in result.stdout + result.stderr, "Deployment output disclosed a credential")
                return shlex.split(next(line for line in result.stdout.splitlines()
                                        if line.startswith("[dry-run] docker ") and line.endswith(" config --quiet")))[1:]

            # Only replay the offline Compose render printed by the helper.
            config = printed_config()
            self.assertEqual(["docker", "--context", "default", "compose"], config[:4])
            self.assertEqual(["config", "--quiet"], config[-2:])
            rendered = subprocess.run(
                [*config[:-1], "--format", "json"], env=env, capture_output=True, text=True, timeout=30, check=True,
            )
            settings = json.loads(rendered.stdout)["services"]["hvo-website"]["environment"]
            self.assertEqual(OWNER_ID, settings.get(BINDING))
            self.assertEqual("fixture-api", settings.get("ApiBearer__ValidAudiences__0"))
            self.assertEqual("", settings.get("ApiBearer__ValidAudience"))

            tagged = printed_config(("--tag", "fixture"))
            overlays = [tagged[i + 1] for i, arg in enumerate(tagged) if arg == "-f"]
            self.assertEqual([str(deploy / "docker-compose.yml"), str(overlay)], overlays[:2])
            self.assertEqual(3, len(overlays))
            self.assertTrue(Path(overlays[-1]).name.startswith("hvo-website-override."))
