# Serviços locais RIDE

Serviços de IA que rodam na própria máquina, em Docker, para o VHToolkit do INCT:
reconhecimento facial (OpenFace), reconhecimento de fala, síntese de voz e modelo de linguagem.
Nada sai da máquina e nenhuma chave de API é necessária.

O código de cada serviço vem do submódulo [`RideServices`](../../RideServices)
(`USC-ICT/ride-services`), que fica igual ao repositório oficial. O que é do laboratório
está aqui, em [`compose.yaml`](compose.yaml): portas, vozes pt-BR e imagens que rodam só em CPU,
inclusive em Mac Apple Silicon.

## Serviços

| Serviço | Função | Porta | Provedor no Unity | Situação no Mac |
|---|---|---|---|---|
| `openface` | Rosto, landmarks, olhar, emoções e action units | 5101 | Sensing → OpenFace (Local) | testado (pipeline; rosto real ainda não) |
| `piper` | Voz (TTS), `pt_BR-faber-medium` | 9003 | TTS → Piper | testado |
| `faster-whisper` | Fala para texto (ASR), modelo `small` | 9005 | ASR → FasterWhisper | pronto, não testado |
| `kokoro` | Voz (TTS), vozes `pf_dora`, `pm_alex`, `pm_santa` | 8880 | TTS → Kokoro | pronto, não testado |
| `xtts` | Voz (TTS) com clonagem, XTTS v2 | 9004 | TTS → XTTS | experimental em arm64 |
| `ollama` | LLM local (`phi4-mini`, `qwen3:1.7b`) | 11434 | NLP → Ollama | pronto, não testado |

As portas são as que o Unity espera: nesta versão do RIDE os endereços estão fixos no código,
não no `ride.json`. O Piper fica em 9003 porque o relay local do Unity ocupa a 9002, e o
[`DemoControllerBase`](../../VHUnityURP/Assets/VHShared/Scripts/DemoControllerBase.cs) já aponta o
Piper para 9003. Todas as portas são publicadas só em `127.0.0.1`.

Ficaram de fora: `vllm` (exige GPU NVIDIA) e `rag-proxy` (o projeto .NET referencia fontes do RIDE
que não estão no repositório `ride-services`). Para RAG, o laboratório usa o `rag-inct`.

## Uso no Mac

Pré-requisito: Docker Desktop aberto. Na raiz do repositório:

```bash
scripts/macos/ride-services.sh doctor
```

```bash
scripts/macos/ride-services.sh up openface piper
```

```bash
scripts/macos/ride-services.sh status
```

```bash
scripts/macos/ride-services.sh test
```

```bash
scripts/macos/ride-services.sh down
```

Outros comandos: `up all`, `down piper` (para um só), `logs openface`.
O primeiro `up` de cada serviço constrói a imagem e baixa os modelos; os seguintes são rápidos.
Os modelos ficam em volumes Docker (`vhlab-ride-services_*`) e sobrevivem a `down`.

Para mudar idioma, vozes ou modelos, copie [`.env.example`](.env.example) para `.env`
nesta pasta. O `.env` não é versionado.

## Recursos

A VM do Docker Desktop tem 8 GB de memória por padrão. OpenFace (~0,8 GB), Whisper `small`
(~1 GB) e Piper (~0,1 GB) cabem juntos. Ollama com `phi4-mini` pede mais ~4 GB: suba só o que for usar.

Espaço em disco aproximado (imagem + modelos): OpenFace 2,6 GB, Whisper 1,5 GB, Piper 0,5 GB,
Kokoro 3 GB, XTTS 6 GB, Ollama 0,5 GB + 5 GB de modelos. No Mac, tudo isso fica no disco do
sistema, dentro da imagem do Docker Desktop. O `doctor` avisa quando há menos de 15 GB livres.

**Ollama:** no Docker do Mac ele roda só em CPU. Para usar a GPU (Metal), instale o Ollama
nativo, rode `ollama pull phi4-mini` e `ollama pull qwen3:1.7b`, e não suba o perfil `ollama`:
o Unity acessa a mesma porta 11434.

## Configuração no Unity

Com os serviços no ar, selecione os provedores locais no menu de debug do Unity (Editor ou
build Windows). WebGL e celular não acessam esses serviços.

### OpenFace

No Editor e no build desktop, o sensing já começa em **OpenFace (Local)**. No menu de debug,
aba **Sensing**:

1. A linha de status mostra `OpenFace: ready (cpu)` quando o serviço responde. Se aparecer
   `offline`, suba o serviço e clique em **Check OpenFace**.
2. Ligue **Webcam On** e **Sensing On**. Os resultados aparecem logo abaixo: confiança, olhar,
   número de action units e emoção.
3. **Mirroring On** faz o personagem espelhar a emoção detectada.

O Unity manda um quadro da webcam a cada 0,33 s para `http://127.0.0.1:5101/analyze`. Para usar
outro endereço (por exemplo, o OpenFace em outra máquina do laboratório), passe na linha de
comando do build `-openFaceUrl http://HOST:5101/analyze` ou defina a variável de ambiente
`VHLAB_OPENFACE_URL`. O código fica em
[`VHLabOpenFace.cs`](../../VHUnityURP/Assets/VHShared/Scripts/Sensing/VHLabOpenFace.cs).

Para testar a conexão sem abrir a cena, use o menu **VHLab > Services > Check OpenFace** ou,
com o Editor fechado:

```bash
"/Volumes/KINGSTON/Unity/Hub/Editor/6000.5.11f1/Unity.app/Contents/MacOS/Unity" -batchmode -quit -nographics -projectPath VHUnityURP -executeMethod VHLab.Editor.OpenFaceCheck.RunFromCommandLine -logFile -
```

Sem imagem, ele envia um quadro cinza: confere o caminho inteiro, mas não detecta rosto. Para
testar com uma foto, acrescente `-openFaceImage caminho/da/foto.jpg`; nesse caso o teste falha
se nenhum rosto for encontrado.

### Pendências

- **Whisper em português:** o provedor envia `language=en` (campo `m_language` do prefab do
  RIDE), o que sobrepõe o `WHISPER_LANGUAGE=pt` do servidor. É preciso mudar para `pt` no Unity.
- **Uso dos dados do OpenFace:** hoje eles só aparecem no menu de debug e no espelhamento de
  emoção. Registrar para pesquisa ou enviar ao LLM ainda não está implementado.

## Licenças

- **OpenFace 3.0:** uso em pesquisa interna, sem fins comerciais. Não distribua a imagem nem o
  volume de modelos e não dê acesso a terceiros sem permissão da CMU.
- **XTTS v2:** Coqui Public Model License (não comercial). `COQUI_TOS_AGREED=1` vem do
  serviço original.
- **Piper:** `piper-tts` 1.4 é GPL-3.0.
- Detalhes em [`RideServices/THIRD_PARTY_LICENSES.md`](../../RideServices/THIRD_PARTY_LICENSES.md).

## Atualizar os serviços do RIDE

```bash
git -C RideServices pull origin main
```

Depois, faça commit do novo ponteiro do submódulo e rode `up` de novo para reconstruir.
