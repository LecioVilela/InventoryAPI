import argparse
import base64
import fcntl
import json
import os
import platform
import plistlib
import pwd
import re
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import threading
import time
from contextlib import contextmanager
from datetime import datetime, timezone
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parent
HOME = Path(pwd.getpwuid(os.getuid()).pw_dir)
ROOT = HOME / "Library/Application Support/InventoryAPI"
DOTNET = Path("/usr/local/share/dotnet")
PGDATA = Path("/opt/homebrew/var/postgresql@18")
PGBIN = Path("/opt/homebrew/opt/postgresql@18/bin")
FRAMEWORKS = {"Microsoft.NETCore.App", "Microsoft.AspNetCore.App"}
PATCH = "10.0.15"
LABELS = {"api": "com.inventoryapi.local.api", "pg": "sh.brew.postgresql@18"}
LEGACY_PG = "homebrew.mxcl.postgresql@18"
GUI = f"gui/{os.getuid()}"
BASE_ENV = {"HOME": str(HOME), "PATH": "/usr/bin:/bin:/usr/sbin:/sbin", "LANG": "en_US.UTF-8"}
HTTPS = "https://localhost:7080"


class ServiceError(Exception):
    pass


def command(args, *, timeout=15, required=True, env=None):
    result = subprocess.run([str(arg) for arg in args], env=BASE_ENV if env is None else env,
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=timeout,
                            text=True, errors="replace")
    if required and result.returncode:
        raise ServiceError(f"{Path(args[0]).name} falhou (código {result.returncode}).")
    return result


def private(path, directory=False, exact=True):
    info = path.lstat()
    kind = stat.S_ISDIR if directory else stat.S_ISREG
    mask = 0o077 if exact else 0o022
    if info.st_uid != os.getuid() or not kind(info.st_mode) or info.st_mode & mask:
        raise ServiceError(f"Propriedade, tipo ou permissões inválidas para {path.name}.")
    if sys.platform == "darwin":
        acl = command(["/bin/ls", "-lde", path]).stdout.splitlines()
        if any(re.match(r"\s+\d+:", line) and re.search(r"\sallow(?:\s|$)", line) for line in acl[1:]):
            raise ServiceError(f"ACL permissiva em {path.name}.")


def directory(path):
    path.mkdir(mode=0o700, exist_ok=True)
    private(path, directory=True)


def trusted_home_path(path):
    if not path.is_absolute() or ".." in path.parts or not path.is_relative_to(HOME):
        raise ServiceError("Caminho fora da conta local.")
    for parent in path.parents:
        private(parent, directory=True, exact=False)
        if parent == HOME:
            break


def atomic_write(path, contents):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as output:
        temporary = Path(output.name)
        try:
            output.write(contents)
            output.flush()
            os.fsync(output.fileno())
            output.close()
            os.replace(temporary, path)
        finally:
            temporary.unlink(missing_ok=True)


@contextmanager
def lock(path):
    fd = os.open(path, os.O_CREAT | os.O_NOFOLLOW | os.O_WRONLY, 0o600)
    try:
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise ServiceError("Outra operação ou instância está em andamento.") from None
        yield
    finally:
        os.close(fd)


def selection(root):
    index = root / "selection.json"
    if not index.exists():
        return {"current": None, "previous": None}
    private(index)
    data = json.loads(index.read_text())
    if set(data) != {"current", "previous"} or any(
        name is not None and (not isinstance(name, str) or not re.fullmatch(r"[a-zA-Z0-9_-]+", name))
        for name in data.values()
    ):
        raise ServiceError("Seleção de releases inválida.")
    return data


def select_release(root, name, validate):
    if not name or not re.fullmatch(r"[a-zA-Z0-9_-]+", name):
        raise ServiceError("Release indisponível.")
    target = root / "releases" / name
    if not target.is_dir() or target.is_symlink():
        raise ServiceError("Release indisponível.")
    validate(target)
    current = selection(root)["current"]
    if current != name:
        atomic_write(root / "selection.json", json.dumps({"current": name, "previous": current}).encode())


def validate_runtime(file):
    options = json.loads(file.read_text())["runtimeOptions"]
    frameworks = options.get("frameworks", [])
    if (options.get("rollForward") != "Disable" or len(frameworks) != len(FRAMEWORKS)
            or {item["name"]: item["version"] for item in frameworks} != dict.fromkeys(FRAMEWORKS, PATCH)
            or "framework" in options or "includedFrameworks" in options):
        raise ServiceError("O apphost exige os dois runtimes 10.0.15 com roll-forward desabilitado.")


def validate_release(path):
    private(path, directory=True)
    config = path / "Inventory.API.runtimeconfig.json"
    for name in ("Inventory.API", "Inventory.API.dll", config.name,
                 "Inventory.API.deps.json", "appsettings.json", "appsettings.Development.json"):
        private(path / name)
    validate_runtime(config)
    for framework in FRAMEWORKS:
        if not (DOTNET / "shared" / framework / PATCH).is_dir():
            raise ServiceError("Runtime .NET ou ASP.NET Core 10.0.15 ausente.")
    apphost = path / "Inventory.API"
    if not os.access(apphost, os.X_OK) or command(["/usr/bin/lipo", "-archs", apphost]).stdout.strip() != "arm64":
        raise ServiceError("O apphost precisa ser executável ARM64.")
    base = json.loads((path / "appsettings.json").read_text())
    development = json.loads((path / "appsettings.Development.json").read_text())
    if (base.get("Kestrel") != {"Endpoints": {"Http": {"Url": "http://localhost:5080"},
                                            "Https": {"Url": HTTPS}}}
            or base.get("LocalHttpsRedirection") is not True
            or set(development) - {"Serilog"} or (path / "appsettings.Production.json").exists()):
        raise ServiceError("A configuração publicada precisa preservar loopback e HTTPS.")


def build_release(repository, target):
    sdk_env = {**BASE_ENV, "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_NOLOGO": "1"}
    cache = repository / "artifacts/dotnet/.nuget/packages"
    if cache.is_dir():
        sdk_env["NUGET_PACKAGES"] = str(cache)
    command([DOTNET / "dotnet", "publish", repository / "src/Inventory.API", "-c", "Release",
             "-r", "osx-arm64", "--self-contained", "false", "--no-restore",
             "--disable-build-servers", "-m:1", "-p:UseSharedCompilation=false",
             f"-p:RuntimeFrameworkVersion={PATCH}", "-p:RollForward=Disable", "-o", target],
            timeout=240, env=sdk_env)
    config = target / "Inventory.API.runtimeconfig.json"
    options = json.loads(config.read_text())
    # The Web SDK can emit Microsoft.AspNetCore.App with a different baseline.
    frameworks = options["runtimeOptions"].get("frameworks", [])
    if {item["name"] for item in frameworks} != FRAMEWORKS or len(frameworks) != len(FRAMEWORKS):
        raise ServiceError("A publicação não declarou ambos os frameworks compartilhados.")
    for item in frameworks:
        item["version"] = PATCH
    atomic_write(config, json.dumps(options, indent=2).encode())
    for entry in target.rglob("*"):
        if entry.is_symlink():
            raise ServiceError("A publicação contém link simbólico.")
        entry.chmod(0o700 if entry.is_dir() or entry.name == "Inventory.API" else 0o600)
    validate_release(target)


def render_job(root, kind):
    job = plistlib.loads((SCRIPTS / "launch-agent.plist").read_bytes())
    job["Label"] = LABELS[kind]
    job["ProgramArguments"] += ["-I", "-B", str(root / "service.py"), "run", kind]
    job["WorkingDirectory"] = str(root)
    job["ExitTimeOut"] = 120 if kind == "pg" else 45
    return plistlib.dumps(job)


def write_job(root, kind, path):
    payload = render_job(root, kind)
    with tempfile.NamedTemporaryFile(dir=path.parent) as check:
        check.write(payload)
        check.flush()
        command(["/usr/bin/plutil", "-lint", check.name])
    atomic_write(path, payload)


def job_path(kind):
    return HOME / "Library/LaunchAgents" / f"{LABELS[kind]}.plist"


def job_target(kind):
    return f"{GUI}/{LABELS[kind]}"


def loaded(kind):
    return command(["/bin/launchctl", "print", job_target(kind)], required=False)


def reject_other_pg_jobs():
    for label in (LABELS["pg"], LEGACY_PG):
        domains = ("system", GUI, f"user/{os.getuid()}") if label == LEGACY_PG else ("system",)
        for domain in domains:
            if command(["/bin/launchctl", "print", f"{domain}/{label}"], required=False).returncode == 0:
                raise ServiceError("Outro serviço PostgreSQL foi encontrado no launchd.")
        if os.path.lexists(Path("/Library/LaunchDaemons") / f"{label}.plist"):
            raise ServiceError("Existe um plist PostgreSQL de sistema.")
    if os.path.lexists(job_path("pg").with_name(f"{LEGACY_PG}.plist")):
        raise ServiceError("Existe um plist PostgreSQL legado na sessão do usuário.")
    user = command(["/bin/launchctl", "print", f"user/{os.getuid()}/{LABELS['pg']}"], required=False)
    if user.returncode == 0:
        gui = loaded("pg")
        def running_identity(result):
            path = re.search(r"(?m)^\s*path = (.+)$", result.stdout)
            pid = re.search(r"(?m)^\s*pid = (\d+)\s*$", result.stdout)
            return (path.group(1), pid.group(1)) if path and pid else None

        same_output = user.stdout.splitlines()[1:] == gui.stdout.splitlines()[1:]
        same_process = running_identity(user) is not None and running_identity(user) == running_identity(gui)
        if gui.returncode or not (same_output or same_process):
            raise ServiceError("Existe outro serviço PostgreSQL no domínio do usuário.")


def verify_job(kind, result=None):
    path = job_path(kind)
    private(path.parent, directory=True, exact=False)
    private(path, exact=kind == "api")
    if plistlib.loads(path.read_bytes()) != plistlib.loads(render_job(ROOT, kind)):
        raise ServiceError("O plist registrado não pertence a esta instalação.")
    if result is not None and not re.search(r"(?m)^\s*path = " + re.escape(str(path)) + r"\s*$", result.stdout):
        raise ServiceError("O agente carregado tem origem diferente da instalação.")


def pg_options(root):
    socket = '"' + str(root / "socket").replace('"', '""') + '"'
    return {
        "data_directory": str(PGDATA), "listen_addresses": "127.0.0.1", "port": "5432",
        "hba_file": str(root / "pg_hba.conf"), "unix_socket_directories": socket,
        "unix_socket_permissions": "0700", "password_encryption": "scram-sha-256",
        "logging_collector": "off", "log_destination": "stderr", "log_statement": "none",
        "log_min_error_statement": "panic", "log_parameter_max_length": "0",
        "log_parameter_max_length_on_error": "0",
    }


def pg_command(root):
    args = [PGBIN / "postgres", "-D", PGDATA]
    for name, value in pg_options(root).items():
        args.extend(("-c", f"{name}={value}"))
    return args


def validate_pg(root):
    private(PGDATA, directory=True)
    if (PGDATA / "PG_VERSION").read_text().strip() != "18":
        raise ServiceError("O cluster existente deve ser PostgreSQL 18.")
    if len(os.fsencode(root / "socket/.s.PGSQL.5432")) >= 104:
        raise ServiceError("Caminho do socket PostgreSQL excede o limite do macOS.")
    private(root / "socket", directory=True)
    private(root / "pg_hba.conf")
    if (root / "pg_hba.conf").read_bytes() != (root / "baseline.hba").read_bytes():
        raise ServiceError("HBA difere da cópia de referência.")
    for name, expected in pg_options(root).items():
        actual = command([*pg_command(root), "-C", name]).stdout.strip()
        if name == "unix_socket_permissions":
            expected = str(int(expected, 8))
        if actual != expected:
            raise ServiceError(f"Configuração efetiva divergente para {name}.")


def pg_ready():
    return command([PGBIN / "pg_isready", "-h", "127.0.0.1", "-p", "5432", "-t", "2"],
                   required=False, timeout=4).returncode == 0


def expect_pg_stopped():
    status = command([PGBIN / "pg_ctl", "-D", PGDATA, "status"], required=False)
    port = command(["/usr/sbin/lsof", "-nP", "-iTCP:5432", "-sTCP:LISTEN"], required=False)
    if status.returncode != 3 or os.path.lexists(PGDATA / "postmaster.pid") or port.returncode != 1 or port.stdout:
        raise ServiceError("Cluster, arquivo PID ou porta 5432 ainda ocupados. Confirme a parada manual.")


def runtime_credentials():
    secrets = HOME / ".microsoft/usersecrets/InventoryAPI-local/secrets.json"
    trusted_home_path(secrets)
    private(secrets)
    values = json.loads(secrets.read_text(encoding="utf-8-sig"))
    allowed = {"jwt:signingkey", "connectionstrings:inventory", "connectionstrings:inventorymigrations",
               "connectionstrings:inventorytest", "connectionstrings:inventorytestmigrations"}
    if not isinstance(values, dict) or set(key.casefold() for key in values) - allowed:
        raise ServiceError("User Secrets contém configuração fora da política do agente.")
    folded = {key.casefold(): value for key, value in values.items()}
    if len(folded) != len(values):
        raise ServiceError("User Secrets contém chaves duplicadas.")
    signing_key = folded.get("jwt:signingkey", "")
    if len(base64.b64decode("".join(signing_key.split()), validate=True)) < 32:
        raise ServiceError("Chave JWT existente inválida.")
    connection = folded.get("connectionstrings:inventory", "")
    entries = {}
    pattern = re.compile(r"""\s*([^=;]+?)\s*=\s*(?:"((?:""|[^"])*)"|'((?:''|[^'])*)'|([^;'"]*?))\s*(?:;|$)""")
    offset = 0
    while offset < len(connection):
        match = pattern.match(connection, offset)
        if match is None:
            raise ServiceError("Sintaxe do perfil PostgreSQL inválida.")
        name, double, single, plain = match.groups()
        name = name.strip().casefold()
        if name in entries:
            raise ServiceError("Perfil PostgreSQL contém parâmetro duplicado.")
        entries[name] = (double.replace('""', '"') if double is not None else
                         single.replace("''", "'") if single is not None else plain)
        offset = match.end()
    if (set(entries) - {"host", "port", "database", "username", "passfile"}
            or entries.get("host") != "127.0.0.1" or entries.get("port", "5432") != "5432"
            or entries.get("database") != "inventory_dev" or entries.get("username") != "inventory_app"):
        raise ServiceError("O serviço requer o perfil de runtime de Development em loopback com Passfile.")
    passfile = Path(entries.get("passfile", ""))
    if (not passfile.is_absolute() or passfile.is_relative_to(ROOT)
            or (SCRIPTS != ROOT and passfile.is_relative_to(SCRIPTS.parents[1]))):
        raise ServiceError("O Passfile precisa estar fora da implantação e dentro da conta local.")
    trusted_home_path(passfile)
    private(passfile)
    return signing_key, connection


def log_event(path, message, limit=262144):
    line = f"{datetime.now(timezone.utc).isoformat(timespec='seconds')} {message}\n".encode()
    if path.exists():
        private(path)
        if path.stat().st_size + len(line) > limit:
            for older, newer in ((1, 2), (0, 1)):
                source = path if older == 0 else path.with_suffix(path.suffix + f".{older}")
                if source.exists():
                    private(source)
                    os.replace(source, path.with_suffix(path.suffix + f".{newer}"))
    with os.fdopen(os.open(path, os.O_APPEND | os.O_CREAT | os.O_NOFOLLOW | os.O_WRONLY, 0o600), "ab") as log:
        log.write(line[:limit])


def classify(line):
    events = (
        (b"now listening on:", "Kestrel listening"),
        (b"application is shutting down", "Kestrel shutdown"),
        (b"unable to configure https endpoint", "Kestrel HTTPS certificate unavailable"),
        (b"address already in use", "Listener address already in use"),
        (b"database system is ready to accept connections", "PostgreSQL ready"),
        (b"database system is shut down", "PostgreSQL shutdown"),
        (b"password authentication failed", "PostgreSQL rejected authentication"),
        (b"could not load pg_hba.conf", "PostgreSQL could not load HBA"),
        (b"postmaster.pid", "PostgreSQL data directory lock diagnostic"),
    )
    line = line.lower()
    return next((event for part, event in events if part in line), None)


def supervise(kind, args, cwd, env):
    def consume(stream, path):
        with stream:
            while True:
                line = stream.readline(8192)
                if not line:
                    break
                event = classify(line)
                if event:
                    try:
                        log_event(path, event)
                    except (OSError, ServiceError):
                        # Keep draining the pipe even when the filesystem is unavailable.
                        pass

    with lock(ROOT / f"{kind}.running"):
        started = ROOT / "logs" / f"{kind}.lifecycle.log"
        log_event(started, "Starting managed process")
        child = None
        stopping = False

        def shutdown(_sig, _frame):
            nonlocal stopping
            stopping = True
            if child is not None and child.poll() is None:
                child.send_signal(signal.SIGINT if kind == "pg" else signal.SIGTERM)

        signal.signal(signal.SIGTERM, shutdown)
        signal.signal(signal.SIGINT, shutdown)
        if stopping:
            return 0
        child = subprocess.Popen(args, cwd=cwd, env=env, stdin=subprocess.DEVNULL,
                                 stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        if stopping:
            shutdown(None, None)
        threads = []
        for name, stream in (("stdout", child.stdout), ("stderr", child.stderr)):
            thread = threading.Thread(target=consume, args=(stream, ROOT / "logs" / f"{kind}.{name}.log"), daemon=True)
            thread.start()
            threads.append(thread)
        identity = ROOT / f"{kind}.process.json"
        try:
            atomic_write(identity, json.dumps({"supervisor": os.getpid(), "child": child.pid}).encode())
            status = child.wait()
        finally:
            if child.poll() is None:
                shutdown(None, None)
                child.wait(timeout=30)
            identity.unlink(missing_ok=True)
        for thread in threads:
            thread.join(timeout=2)
        log_event(started, f"Managed process exited ({status})")
        return 0 if stopping or (kind == "pg" and status == 0) else 1


def reset_retries(kind):
    (ROOT / f"{kind}.attempts").unlink(missing_ok=True)


def allow_launch(kind):
    path = ROOT / f"{kind}.attempts"
    now = time.time()
    attempts = []
    if os.path.lexists(path):
        private(path)
        attempts = [stamp for stamp in json.loads(path.read_text()) if now - 600 < stamp <= now]
    if len(attempts) >= 3:
        log_event(ROOT / "logs" / f"{kind}.lifecycle.log", "Startup retry limit reached")
        return False
    atomic_write(path, json.dumps([*attempts, now]).encode())
    return True


def run_job(kind, production=False):
    private(ROOT, directory=True)
    private(ROOT / "logs", directory=True)
    if not production:
        info = loaded(kind)
        verify_job(kind, info)
        pid = re.search(r"(?m)^\s*pid = (\d+)\s*$", info.stdout)
        if not pid or int(pid.group(1)) != os.getpid():
            raise ServiceError("O processo precisa pertencer ao LaunchAgent registrado.")
        if not allow_launch(kind):
            return 0
    if kind == "pg":
        validate_pg(ROOT)
        expect_pg_stopped()
        return supervise(kind, pg_command(ROOT), ROOT, BASE_ENV)
    selected = selection(ROOT)["current"]
    if selected is None:
        raise ServiceError("Nenhuma release selecionada.")
    release = ROOT / "releases" / selected
    validate_release(release)
    key, connection = runtime_credentials()
    env_name = "Production" if production else "Development"
    env = {**BASE_ENV, "DOTNET_ROOT_ARM64": str(DOTNET),
           "DOTNET_ENVIRONMENT": env_name, "ASPNETCORE_ENVIRONMENT": env_name}
    if production:
        env.update({"Jwt__SigningKey": key, "ConnectionStrings__Inventory": connection})
    return supervise(kind, [release / "Inventory.API"], release, env)


def http_status(base, path):
    result = command(["/usr/bin/curl", "-q", "--noproxy", "*", "--silent", "--output", "/dev/null",
                      "--write-out", "%{http_code}", "--connect-timeout", "2", "--max-time", "9",
                      base + path], timeout=11, required=False)
    return result.stdout if result.returncode == 0 else "indisponível"


def listener_pids(port):
    result = command(["/usr/sbin/lsof", "-nP", f"-iTCP:{port}", "-sTCP:LISTEN", "-Fp"], required=False)
    return set(re.findall(r"(?m)^p(\d+)$", result.stdout))


def owns_listeners(kind, job, ports):
    parent = re.search(r"(?m)^\s*pid = (\d+)\s*$", job.stdout)
    if not parent:
        return False
    identity = ROOT / f"{kind}.process.json"
    try:
        private(identity)
        process = json.loads(identity.read_text())
    except FileNotFoundError:
        return False
    return process["supervisor"] == int(parent.group(1)) and all(
        listener_pids(port) == {str(process["child"])} for port in ports
    )


def health():
    live = http_status(HTTPS, "/health")
    ready = http_status(HTTPS, "/health/ready")
    database = pg_ready()
    print(f"PostgreSQL TCP: {'aceitando conexões' if database else 'indisponível'}")
    print(f"API HTTPS /health: {live}")
    print(f"API HTTPS /health/ready: {ready}")
    return 0 if database and live == ready == "200" else 1


def api_start():
    current = loaded("api")
    verify_job("api", current if current.returncode == 0 else None)
    if current.returncode:
        if listener_pids(5080) or listener_pids(7080):
            raise ServiceError("Porta 5080 ou 7080 já ocupada.")
        reset_retries("api")
        command(["/bin/launchctl", "bootstrap", GUI, job_path("api")])
    state = loaded("api")
    if not re.search(r"(?m)^\s*state = running\s*$", state.stdout):
        if state.returncode:
            raise ServiceError("A sessão gráfica não registrou o agente.")
        # bootstrap/RunAtLoad may still be launching. Readiness is checked separately.
        if current.returncode == 0:
            if listener_pids(5080) or listener_pids(7080):
                raise ServiceError("Porta 5080 ou 7080 já ocupada.")
            reset_retries("api")
            command(["/bin/launchctl", "kickstart", job_target("api")])
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        state = loaded("api")
        verify_job("api", state)
        if owns_listeners("api", state, (5080, 7080)) and http_status(HTTPS, "/health/ready") == "200":
            return health()
        time.sleep(1)
    return health() or 1


def api_stop():
    result = loaded("api")
    if result.returncode == 0:
        verify_job("api", result)
        command(["/bin/launchctl", "bootout", job_target("api")], timeout=60)
    deadline = time.monotonic() + 45
    while True:
        try:
            with lock(ROOT / "api.running"):
                return
        except ServiceError:
            if time.monotonic() >= deadline:
                raise ServiceError("Desligamento da API ainda em andamento.") from None
            time.sleep(1)


def install():
    private(SCRIPTS / "service.py", exact=False)
    private(SCRIPTS / "launch-agent.plist", exact=False)
    package = ROOT / "service.py"
    template = ROOT / "launch-agent.plist"
    agents = job_path("api").parent
    agents.mkdir(mode=0o700, exist_ok=True)
    private(agents, directory=True, exact=False)
    path = job_path("api")
    current = loaded("api")
    if os.path.lexists(path) or not current.returncode:
        verify_job("api", current if not current.returncode else None)
    for source, destination in ((SCRIPTS / "service.py", package), (SCRIPTS / "launch-agent.plist", template)):
        if source != destination:
            if os.path.lexists(destination):
                private(destination)
            atomic_write(destination, source.read_bytes())
    write_job(ROOT, "api", path)
    print("LaunchAgent instalado. A ativação imediata usa start.sh.")


def postgres(action):
    reject_other_pg_jobs()
    config = ROOT / "postgresql.plist"
    if action == "prepare":
        if not loaded("pg").returncode or os.path.lexists(job_path("pg")):
            raise ServiceError("Já existe um serviço PostgreSQL registrado ou um plist Homebrew.")
        hba = SCRIPTS.parent / "postgresql/pg_hba.inventory.conf"
        payload = hba.read_bytes()
        directory(ROOT / "socket")
        for file in (ROOT / "baseline.hba", ROOT / "pg_hba.conf"):
            if os.path.lexists(file):
                private(file)
                if file.read_bytes() != payload:
                    raise ServiceError("Configuração HBA existente divergente. Preserve-a para análise.")
            else:
                atomic_write(file, payload)
        validate_pg(ROOT)
        write_job(ROOT, "pg", config)
        print("HBA e plist preparados. O cluster ativo não foi alterado.")
        return 0
    current = loaded("pg")
    if not current.returncode:
        verify_job("pg", current)
    if action == "start":
        if current.returncode:
            if os.path.lexists(job_path("pg")):
                raise ServiceError("Existe um plist PostgreSQL fora do controle da operação.")
            private(config)
            if plistlib.loads(config.read_bytes()) != plistlib.loads(render_job(ROOT, "pg")):
                raise ServiceError("Plist PostgreSQL local divergente.")
            validate_pg(ROOT)
            expect_pg_stopped()
            reset_retries("pg")
            command(["/opt/homebrew/bin/brew", "services", "start", "postgresql@18", f"--file={config}"],
                    timeout=120, env={**BASE_ENV, "HOMEBREW_NO_AUTO_UPDATE": "1"})
            verify_job("pg", loaded("pg"))
        elif not listener_pids(5432):
            expect_pg_stopped()
            reset_retries("pg")
            command(["/bin/launchctl", "kickstart", job_target("pg")])
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            state = loaded("pg")
            verify_job("pg", state)
            if owns_listeners("pg", state, (5432,)) and pg_ready():
                print("PostgreSQL aceitando conexões TCP.")
                return 0
            time.sleep(1)
        raise ServiceError("PostgreSQL registrado, mas ainda indisponível.")
    if not current.returncode:
        command(["/opt/homebrew/bin/brew", "services", "stop", "postgresql@18"], timeout=140,
                env={**BASE_ENV, "HOMEBREW_NO_AUTO_UPDATE": "1"})
    else:
        path = job_path("pg")
        if os.path.lexists(path):
            verify_job("pg")
            path.unlink()
    if not loaded("pg").returncode or os.path.lexists(job_path("pg")):
        raise ServiceError("Registro PostgreSQL ainda presente. Não inicie o modo manual.")
    expect_pg_stopped()
    return 0


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("operation", choices=(
        "deploy", "rollback", "install", "uninstall", "start", "stop", "restart",
        "status", "logs", "health", "swagger", "scalar", "postgres", "run", "production-check"))
    parser.add_argument("argument", nargs="?")
    parser.add_argument("--confirm", action="store_true")
    parser.add_argument("--validate", action="store_true")
    args = parser.parse_args()
    op = args.operation
    choices = {"postgres": {"prepare", "start", "stop"}, "run": {"api", "pg"}}
    if ((op in choices and args.argument not in choices[op])
            or (op not in choices and op != "rollback" and args.argument is not None)
            or (args.validate and op != "deploy")):
        parser.error("Argumentos inválidos.")
    if os.getuid() == 0 or platform.system() != "Darwin" or platform.machine() != "arm64":
        raise ServiceError("Execute como usuário no macOS ARM64.")
    if op == "run":
        return run_job(args.argument)
    if op == "production-check":
        if not args.confirm:
            raise ServiceError("O teste Production requer confirmação explícita com --confirm.")
        if listener_pids(5080) or listener_pids(7080):
            raise ServiceError("Porta 5080 ou 7080 já ocupada.")
        return run_job("api", production=True)
    if op in ("health", "status"):
        if op == "status":
            if ROOT.exists():
                private(ROOT, directory=True)
                releases = selection(ROOT)
                print(f"Release selecionada: {releases['current'] or 'nenhuma'}")
                print(f"Release anterior: {releases['previous'] or 'nenhuma'}")
            for kind in LABELS:
                info = loaded(kind)
                state = re.search(r"(?m)^\s*state = ([a-z ]+)$", info.stdout)
                print(f"{kind}: {state.group(1) if state else 'sem agente na sessão gráfica'}")
        return health()
    if op in ("swagger", "scalar"):
        path = "/swagger/index.html" if op == "swagger" else "/scalar/v1"
        if http_status(HTTPS, path) != "200":
            raise ServiceError("A documentação Development está indisponível via HTTPS.")
        command(["/usr/bin/open", HTTPS + path])
        return 0
    if op == "logs":
        logs = ROOT / "logs"
        private(ROOT, directory=True)
        private(logs, directory=True)
        for path in sorted(logs.glob("*.log")):
            private(path)
            print(f"--- {path.name} ---", flush=True)
            with path.open("rb") as file:
                file.seek(max(0, path.stat().st_size - 16384))
                sys.stdout.buffer.write(b"".join(file.readlines()[-40:]))
                sys.stdout.buffer.flush()
        return 0
    repository = SCRIPTS.parents[1]
    if op == "deploy" and args.validate:
        with tempfile.TemporaryDirectory(prefix="inventory-publish-", dir="/private/tmp") as work:
            build_release(repository, Path(work))
        print("Publicação ARM64 e runtime validados em diretório temporário.")
        return 0
    if not args.confirm:
        raise ServiceError("A operação requer confirmação explícita com --confirm.")
    trusted_home_path(ROOT)
    directory(ROOT)
    directory(ROOT / "logs")
    with lock(ROOT / "management.lock"):
        if op == "deploy":
            directory(ROOT / "releases")
            stage = Path(tempfile.mkdtemp(prefix="release-", dir=ROOT / "releases"))
            try:
                build_release(repository, stage)
                select_release(ROOT, stage.name, validate_release)
            except BaseException:
                if selection(ROOT)["current"] != stage.name:
                    shutil.rmtree(stage)
                raise
            print(f"Release {stage.name} selecionada para o próximo start.")
        elif op == "rollback":
            select_release(ROOT, args.argument or selection(ROOT)["previous"], validate_release)
            print("Release anterior selecionada. Para aplicá-la, reinicie a API.")
        elif op == "install":
            validate_release(ROOT / "releases" / (selection(ROOT)["current"] or "missing"))
            runtime_credentials()
            install()
        elif op in ("stop", "restart", "uninstall"):
            if op == "uninstall" and os.path.lexists(job_path("api")):
                verify_job("api")
            api_stop()
            if op == "restart":
                return api_start()
            if op == "uninstall":
                job_path("api").unlink(missing_ok=True)
        elif op == "start":
            return api_start()
        elif op == "postgres":
            return postgres(args.argument)
    return 0


if __name__ == "__main__":
    os.umask(0o077)
    try:
        sys.exit(main())
    except ServiceError as error:
        if len(sys.argv) > 2 and sys.argv[1] == "run":
            try:
                log_event(ROOT / "logs" / f"{sys.argv[2]}.lifecycle.log", str(error))
            except (OSError, ServiceError):
                pass
        print(str(error), file=sys.stderr)
        sys.exit(0 if len(sys.argv) > 2 and sys.argv[1] == "run" else 2)
    except (OSError, ValueError, KeyError, TypeError, AttributeError, subprocess.SubprocessError):
        if len(sys.argv) > 2 and sys.argv[1] == "run":
            try:
                log_event(ROOT / "logs" / f"{sys.argv[2]}.lifecycle.log", "Startup I/O or configuration failure")
            except (OSError, ServiceError):
                pass
        print("Falha de E/S, configuração ou prazo. Verifique permissões e pré-requisitos.", file=sys.stderr)
        sys.exit(0 if len(sys.argv) > 2 and sys.argv[1] == "run" else 2)
