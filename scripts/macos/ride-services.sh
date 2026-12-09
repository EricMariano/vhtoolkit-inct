#!/usr/bin/env bash
# Controle dos serviços locais RIDE (deploy/services/compose.yaml).
# Compatível com o bash 3.2 do macOS e com Linux.
#
#   scripts/macos/ride-services.sh doctor
#   scripts/macos/ride-services.sh up openface piper
#   scripts/macos/ride-services.sh test
#   scripts/macos/ride-services.sh status
#   scripts/macos/ride-services.sh logs openface
#   scripts/macos/ride-services.sh down            # para todos
#   scripts/macos/ride-services.sh down piper      # para só um

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
COMPOSE_FILE="$ROOT/deploy/services/compose.yaml"
ALL_SERVICES="openface faster-whisper piper kokoro xtts ollama"

compose() { docker compose -f "$COMPOSE_FILE" "$@"; }

die() { echo "erro: $*" >&2; exit 1; }

# Porta no host e URL de verificação de cada serviço.
port_of() {
    case "$1" in
        openface) echo "${OPENFACE_PORT:-5101}" ;;
        faster-whisper) echo 9005 ;;
        piper) echo 9003 ;;
        kokoro) echo 8880 ;;
        xtts) echo 9004 ;;
        ollama) echo 11434 ;;
        *) die "serviço desconhecido: $1 (opções: $ALL_SERVICES)" ;;
    esac
}

health_url() {
    local port; port="$(port_of "$1")"
    case "$1" in
        ollama) echo "http://127.0.0.1:$port/api/tags" ;;
        *) echo "http://127.0.0.1:$port/health" ;;
    esac
}

validate() { for s in "$@"; do port_of "$s" >/dev/null; done; }

profiles_for() { for s in "$@"; do printf -- '--profile %s ' "$s"; done; }

require_submodule() {
    [ -f "$ROOT/RideServices/Services/openface/Dockerfile" ] && return
    echo "Inicializando o submódulo RideServices..."
    git -C "$ROOT" submodule update --init RideServices
}

require_docker() {
    command -v docker >/dev/null || die "Docker não encontrado. Instale o Docker Desktop."
    docker info >/dev/null 2>&1 || die "Docker não está rodando. Abra o Docker Desktop."
}

cmd_doctor() {
    require_docker
    echo "Docker: $(docker version --format '{{.Server.Version}} ({{.Server.Arch}})')"
    local mem; mem="$(docker info --format '{{.MemTotal}}')"
    echo "Memória da VM do Docker: $((mem / 1073741824)) GB"
    [ "$mem" -lt 7000000000 ] && echo "  aviso: OpenFace + Whisper + Ollama juntos pedem pelo menos 8 GB."
    local free_gb; free_gb="$(df -g "$HOME" | awk 'NR==2 {print $4}')"
    echo "Espaço livre no disco do sistema (onde fica a imagem do Docker): ${free_gb} GB"
    [ "$free_gb" -lt 15 ] && echo "  aviso: as imagens e modelos somam vários GB; libere espaço antes de construir tudo."
    [ -f "$ROOT/RideServices/Services/openface/Dockerfile" ] \
        && echo "Submódulo RideServices: ok" \
        || echo "Submódulo RideServices: vazio (será inicializado no primeiro 'up')"
    echo "Portas:"
    for s in $ALL_SERVICES; do
        local p owner; p="$(port_of "$s")"
        owner="$(lsof -nP -iTCP:"$p" -sTCP:LISTEN 2>/dev/null | awk 'NR==2 {print $1}' || true)"
        printf '  %-15s %-6s %s\n' "$s" "$p" "${owner:-livre}"
    done
    command -v ollama >/dev/null && echo "Ollama nativo instalado: use-o em vez do perfil 'ollama' para ter GPU (Metal)."
    return 0
}

cmd_up() {
    [ $# -gt 0 ] || die "informe os serviços (opções: $ALL_SERVICES, ou all)"
    [ "$1" = all ] && set -- $ALL_SERVICES
    validate "$@"
    require_docker
    require_submodule
    # shellcheck disable=SC2046
    compose $(profiles_for "$@") up -d --build "$@"
    echo "Subindo. O primeiro início baixa modelos; acompanhe com: $0 logs <serviço>"
}

cmd_down() {
    require_docker
    if [ $# -eq 0 ]; then
        compose --profile '*' down
    else
        validate "$@"
        # shellcheck disable=SC2046
        compose $(profiles_for "$@") rm -sf "$@"
    fi
}

cmd_status() {
    require_docker
    for s in $ALL_SERVICES; do
        local state code
        state="$(docker inspect -f '{{.State.Status}}{{if .State.Health}} ({{.State.Health.Status}}){{end}}' "vhlab-$s" 2>/dev/null)" || state='parado'
        code="$(curl -s -o /dev/null -m 3 -w '%{http_code}' "$(health_url "$s")" || true)"
        printf '%-15s %-22s %-28s http %s\n' "$s" "$state" "$(health_url "$s")" "${code:-000}"
    done
}

cmd_logs() {
    [ $# -eq 1 ] || die "uso: $0 logs <serviço>"
    validate "$1"
    compose --profile "$1" logs -f --tail 100 "$1"
}

test_service() {
    local s="$1" base="http://127.0.0.1:$(port_of "$1")" tmp
    tmp="$(mktemp -d)"
    if ! curl -sf -m 5 "$(health_url "$s")" >/dev/null; then
        echo "[$s] fora do ar em $(health_url "$s")"; rm -rf "$tmp"; return 1
    fi
    case "$s" in
        openface)
            curl -sf -m 10 "$base/capabilities"; echo
            # Envia um quadro sem rosto pelo mesmo contrato do Unity: valida o pipeline inteiro.
            docker exec vhlab-openface python -c "
import base64, json, time, urllib.request, numpy as np, cv2
_, jpg = cv2.imencode('.jpg', np.full((480, 640, 3), 128, np.uint8))
body = json.dumps({'image_base64': base64.b64encode(jpg.tobytes()).decode(), 'include_landmarks': True,
                   'include_gaze': True, 'include_emotions': True, 'include_action_units': True}).encode()
start = time.time()
req = urllib.request.Request('http://127.0.0.1:5101/analyze', body, {'Content-Type': 'application/json'})
result = json.load(urllib.request.urlopen(req, timeout=60))
print('analyze: %.2f s, faces=%d' % (time.time() - start, len(result['faces'])))
" ;;
        faster-whisper)
            curl -sf -m 5 "$base/health"; echo ;;
        piper)
            curl -sf -m 120 -X POST "$base/synthesize" -H 'Content-Type: application/json' \
                -d '{"text":"Olá, eu sou o humano virtual do laboratório."}' -o "$tmp/out.json"
            python3 -c "import json,sys; d=json.load(open(sys.argv[1])); print({k: v for k, v in d.items() if not isinstance(v, str) or len(v) < 80})" "$tmp/out.json" ;;
        kokoro)
            curl -sf -m 180 -X POST "$base/v1/audio/speech" -H 'Content-Type: application/json' \
                -d '{"input":"Olá, eu sou o humano virtual do laboratório.","voice":"pf_dora"}' -o "$tmp/out.wav"
            echo "áudio: $(wc -c < "$tmp/out.wav") bytes" ;;
        xtts)
            curl -sf -m 300 -X POST "$base/synthesize" -H 'Content-Type: application/json' \
                -d '{"text":"Olá, eu sou o humano virtual do laboratório."}' -o "$tmp/out.json"
            echo "resposta: $(wc -c < "$tmp/out.json") bytes" ;;
        ollama)
            curl -sf -m 5 "$base/api/tags" | python3 -c "import json,sys; print('modelos:', [m['name'] for m in json.load(sys.stdin)['models']])" ;;
    esac
    local rc=$?
    rm -rf "$tmp"
    [ $rc -eq 0 ] && echo "[$s] ok" || echo "[$s] falhou"
    return $rc
}

cmd_test() {
    local only_running=0 failed=0 tested=0
    if [ $# -eq 0 ]; then only_running=1; set -- $ALL_SERVICES; fi
    validate "$@"
    for s in "$@"; do
        # Sem argumentos, testa só o que está rodando.
        if [ $only_running -eq 1 ] && ! docker inspect "vhlab-$s" >/dev/null 2>&1; then continue; fi
        tested=1
        test_service "$s" || failed=1
    done
    [ $tested -eq 1 ] || echo "Nenhum serviço rodando."
    return $failed
}

usage() { sed -n '2,11p' "$0" | sed 's/^# \{0,1\}//'; }

case "${1:-}" in
    doctor) shift; cmd_doctor ;;
    up) shift; cmd_up "$@" ;;
    down) shift; cmd_down "$@" ;;
    status) shift; cmd_status ;;
    logs) shift; cmd_logs "$@" ;;
    test) shift; cmd_test "$@" ;;
    *) usage; exit 1 ;;
esac
