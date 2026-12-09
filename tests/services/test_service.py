import importlib.util
import json
import os
import plistlib
import signal
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[2] / "scripts/services"
spec = importlib.util.spec_from_file_location("inventory_service", SCRIPTS / "service.py")
service = importlib.util.module_from_spec(spec)
spec.loader.exec_module(service)


class Services(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="Inventário & teste ")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)

    def test_development_profile_and_debugger_use_disjoint_loopback_endpoints(self):
        repo = SCRIPTS.parents[1]
        api = repo / "src/Inventory.API"
        published = json.loads((api / "appsettings.json").read_text())
        profile = json.loads((api / "Properties/launchSettings.json").read_text())["profiles"]["InventoryAPI"]
        configured = profile["environmentVariables"]
        for name, url in (("Http", "http://localhost:5081"), ("Https", "https://localhost:7081")):
            self.assertEqual(configured[f"Kestrel__Endpoints__{name}__Url"], url)
            self.assertNotEqual(published["Kestrel"]["Endpoints"][name]["Url"], url)
        self.assertEqual(configured["Inventory__RequiredRuntimeDatabase"], "inventory_dev")
        debugger = json.loads((repo / ".vscode/launch.json").read_text())["configurations"][0]
        tasks = json.loads((repo / ".vscode/tasks.json").read_text())["tasks"]
        self.assertEqual(debugger["launchSettingsProfile"], "InventoryAPI")
        self.assertNotIn("env", debugger)
        task = next(task for task in tasks if task["label"] == debugger["preLaunchTask"])
        self.assertIn("Debug", task["args"])

    def test_plists_preserve_absolute_paths(self):
        for kind in ("api", "pg"):
            job = plistlib.loads(service.render_job(self.root, kind))
            self.assertEqual(job["WorkingDirectory"], str(self.root))
            self.assertIn(str(self.root / "service.py"), job["ProgramArguments"])
            self.assertEqual(job["EnvironmentVariables"], {})
            self.assertTrue(job["RunAtLoad"])
            self.assertFalse(job["KeepAlive"]["SuccessfulExit"])
            self.assertEqual(job["StandardErrorPath"], "/dev/null")

    def test_pg_command_quotes_a_single_stable_socket_directory(self):
        root = self.root / 'Application Support, "Inventory"'
        args = service.pg_command(root)
        self.assertIn(f'unix_socket_directories="{str(root / "socket").replace(chr(34), chr(34)*2)}"', args)
        self.assertIn("listen_addresses=127.0.0.1", args)
        self.assertIn("password_encryption=scram-sha-256", args)

    def test_retry_limit_can_be_reset(self):
        service.directory(self.root / "logs")
        with patch.object(service, "ROOT", self.root):
            for _ in range(3):
                self.assertTrue(service.allow_launch("api"))
            self.assertFalse(service.allow_launch("api"))
            service.reset_retries("api")
            self.assertTrue(service.allow_launch("api"))

    def test_readiness_requires_both_listeners_to_belong_to_managed_child(self):
        job = subprocess.CompletedProcess([], 0, stdout="\tpid = 100\n")
        service.atomic_write(self.root / "api.process.json", b'{"supervisor":100,"child":101}')
        with patch.object(service, "ROOT", self.root):
            with patch.object(service, "listener_pids", side_effect=[{"101"}, {"102"}]):
                self.assertFalse(service.owns_listeners("api", job, (5080, 7080)))
            with patch.object(service, "listener_pids", return_value={"101"}):
                self.assertTrue(service.owns_listeners("api", job, (5080, 7080)))

    def test_pg_stop_removes_only_its_owned_unloaded_plist(self):
        destination = self.root / "postgresql.plist"
        unloaded = subprocess.CompletedProcess([], 113, stdout="")
        with patch.object(service, "ROOT", self.root), patch.object(service, "job_path", return_value=destination):
            with patch.object(service, "reject_other_pg_jobs"), patch.object(service, "loaded", return_value=unloaded):
                with patch.object(service, "expect_pg_stopped"):
                    foreign = plistlib.dumps({"Label": service.LABELS["pg"], "RunAtLoad": True})
                    service.atomic_write(destination, foreign)
                    with self.assertRaises(service.ServiceError):
                        service.postgres("stop")
                    self.assertEqual(destination.read_bytes(), foreign)
                    service.atomic_write(destination, service.render_job(self.root, "pg"))
                    self.assertEqual(service.postgres("stop"), 0)
                    self.assertFalse(destination.exists())

    def test_private_directory_rejects_symlink_and_writable_parent(self):
        target = self.root / "target"
        service.directory(target)
        alias = self.root / "alias"
        alias.symlink_to(target)
        with self.assertRaises(service.ServiceError):
            service.private(alias, directory=True)
        os.chmod(target, 0o777)
        with patch.object(service, "HOME", self.root):
            with self.assertRaises(service.ServiceError):
                service.trusted_home_path(target / "pgpass")

    def test_failed_release_selection_preserves_previous(self):
        for name in ("first", "second"):
            (self.root / "releases" / name).mkdir(parents=True)
        service.select_release(self.root, "first", lambda _: None)
        with self.assertRaises(service.ServiceError):
            service.select_release(self.root, "missing", lambda _: None)
        self.assertEqual(service.selection(self.root)["current"], "first")
        service.select_release(self.root, "second", lambda _: None)
        service.select_release(self.root, "second", lambda _: None)
        self.assertEqual(service.selection(self.root), {"current": "second", "previous": "first"})
        service.select_release(self.root, "first", lambda _: None)
        self.assertEqual(service.selection(self.root)["current"], "first")

    def test_runtime_rejects_affected_patch_and_roll_forward(self):
        path = self.root / "runtime.json"
        options = {"frameworks": [{"name": name, "version": "10.0.15"} for name in service.FRAMEWORKS],
                   "rollForward": "Disable"}
        path.write_text(json.dumps({"runtimeOptions": options}))
        service.validate_runtime(path)
        options["frameworks"][0]["version"] = "10.0.14"
        path.write_text(json.dumps({"runtimeOptions": options}))
        with self.assertRaises(service.ServiceError):
            service.validate_runtime(path)
        options["frameworks"][0]["version"] = "10.0.15"
        options["rollForward"] = "LatestPatch"
        path.write_text(json.dumps({"runtimeOptions": options}))
        with self.assertRaises(service.ServiceError):
            service.validate_runtime(path)

    def test_diagnostics_rotate_and_drop_untrusted_output(self):
        path = self.root / "api.stderr.log"
        for _ in range(30):
            service.log_event(path, "PostgreSQL rejected authentication", limit=96)
        self.assertLessEqual(len(list(self.root.glob("api.stderr.log*"))), 3)
        self.assertTrue(all(p.stat().st_size <= 96 for p in self.root.glob("api.stderr.log*")))
        self.assertIsNone(service.classify(b"JWT=synthetic-token password=synthetic-password"))
        self.assertEqual(service.classify(b"database system is ready to accept connections"),
                         "PostgreSQL ready")

    def test_supervisor_reports_failure_without_retaining_child_output(self):
        logs = self.root / "logs"
        service.directory(logs)
        handlers = {item: signal.getsignal(item) for item in (signal.SIGINT, signal.SIGTERM)}
        for item, handler in handlers.items():
            self.addCleanup(signal.signal, item, handler)
        emitter = (
            "import sys; print('Now listening on: synthetic-token'); "
            "print('address already in use synthetic-password', file=sys.stderr); sys.exit(9)"
        )
        with patch.object(service, "ROOT", self.root):
            self.assertEqual(service.supervise("api", [sys.executable, "-c", emitter],
                                              self.root, service.BASE_ENV), 1)
        self.assertIn("Kestrel listening", (logs / "api.stdout.log").read_text())
        self.assertIn("Listener address already in use", (logs / "api.stderr.log").read_text())
        plain = "".join(path.read_text() for path in logs.iterdir())
        self.assertIn("Managed process exited (9)", plain)
        self.assertNotIn("synthetic-", plain)
