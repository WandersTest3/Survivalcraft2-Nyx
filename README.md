# Survivalcraft2-Nyx

API própria para Survivalcraft 2, com **multiplayer integrado ao jogo** (não é um mod) e **tradução em português do Brasil**.

Base: código-fonte do Survivalcraft API 1.8 (projeto SC-SPM, versão 1.8.2.0), mantido em `Engine/`, `EntitySystem/`, `Survivalcraft.Windows/` (código do jogo, compartilhado com a versão Android), `Survivalcraft.Android/`, `Survivalcraft.Linux/` e `*.IOS/`. O projeto original não declara licença.

## O que foi adicionado

| Caminho | Descrição |
|---|---|
| `Survivalcraft.Windows/Multiplayer/` | Multiplayer TCP (host/cliente), compilado dentro do assembly `Survivalcraft` |
| `Survivalcraft.Windows/Content/Assets/Lang/pt-BR.json` | Tradução completa (2814 chaves, mesma estrutura do `en-US.json`) |
| `tests/` | Testes de rede e da troca de personagem (sem o jogo) |
| `tools/` | Extração das DLLs de um APK e verificação de compilação |
| `.github/workflows/build-apk.yml` | Compila o APK no GitHub Actions |

## Idioma

O jogo lista os idiomas pelos arquivos de `Lang/`. O `pt-BR` entra na lista automaticamente. Sem idioma salvo, o jogo usa o idioma do sistema e, se ele não existir, `en-US`.

## Multiplayer

Funciona como o "Abrir para LAN" do Minecraft. O código fica em `Survivalcraft.Windows/Multiplayer/` e é compilado dentro do jogo. O `NyxLoader` é registrado sozinho pelo `SurvivalCraftModEntity`, então não é preciso instalar mod.

### Como jogar

1. **Host:** abra um mundo, toque em **Pausar → Multijogador**. O mundo é aberto na rede e aparece o endereço do Wi-Fi (ex.: `192.168.0.10:25565`); toque em **Copiar endereço do Wi-Fi**. Para amigos fora do seu Wi-Fi use a conta online (seção abaixo).
2. **Amigos:** no menu principal, toque em **Entrar em um mundo**, cole o endereço e toque em OK. O mundo do host é baixado e carregado.
3. Na primeira vez, o amigo cria o personagem. Nas próximas, volta com o mesmo personagem, inventário e posição.

O endereço do Wi-Fi só funciona na mesma rede.

### Jogar pela internet com ZeroTier (sem servidor próprio)

O ZeroTier cria uma rede virtual entre os celulares, como se todos estivessem no mesmo Wi-Fi. O jogo usa o modo Wi-Fi normalmente por cima dela. O plano gratuito permite 10 aparelhos e 1 rede.

1. **Host:** instale o app ZeroTier One, crie uma conta em my.zerotier.com, crie uma rede (Create A Network) e copie o Network ID de 16 caracteres.
2. **Todos (host e amigos):** instale o ZeroTier One, toque em **+**, cole o Network ID, entre na rede e aceite o pedido de VPN do Android.
3. **Host:** em my.zerotier.com, na rede, marque **Auth?** para cada aparelho que aparecer na lista de membros.
4. **Host:** abra o mundo em Pausar → Multijogador e toque em **Copiar endereço do ZeroTier** (algo como `10.147.17.5:25565`). Os amigos colam em **Entrar em um mundo**.

Se o endereço não aparecer como "ZeroTier", use **Outros endereços** e escolha o que começa com o prefixo da rede ZeroTier.

### Acesso pela internet (contas e servidor próprio, opcional)

A pasta `server/` tem um servidor pequeno (Node.js) que guarda contas e liga host e amigos pela internet, sem IP, sem VPN e fora do mesmo Wi-Fi. Ele precisa estar ligado numa máquina com IP público; o passo a passo para a Oracle Cloud gratuita, só pelo celular, está em `server/README.md`.

- **Host:** Pausar → Multijogador → **Configurar conta online** (endereço do servidor, nome do mundo e senha). O primeiro que usar um nome fica dono dele. Depois toque em **Copiar código online** (`nome@IP:25570`).
- **Amigos:** **Entrar em um mundo** e colar o código. A partir daí basta digitar o nome do host.
- O cliente está em `RelayClient.cs`. O servidor só repassa bytes; o mundo roda no celular do host.
- O tráfego não é criptografado. Quem souber o nome entra no mundo: o jogo não tem senha de entrada.
- Para ligar: `"UseRelay": true` em `nyx_multiplayer.json`.

### O que sincroniza

- O mundo inteiro na entrada: o host salva e envia o mundo atual, inclusive skin e pacote de texturas personalizados.
- Jogadores: posição, direção, cabeça, agachar, voar e dormir, com o modelo humano, a skin e o nome em cima.
- Blocos colocados e quebrados, nos dois sentidos, inclusive em áreas que ainda não estavam carregadas.
- Hora do dia (o host manda).
- Chat, avisos de entrada e saída, e aviso quando o host fecha o mundo.

O host mantém carregado o terreno em volta de cada amigo, para que as alterações deles sejam salvas no mundo do host. O jogo do host não pausa no menu enquanto o mundo está aberto na rede.

### Limitações

- Criaturas, itens no chão, baús, fornalhas e outros blocos com inventário, clima e dano entre jogadores não são sincronizados. Cada aparelho simula suas próprias criaturas.
- O personagem do amigo fica salvo no aparelho dele (pasta `NyxWorlds`), não no do host.
- Skin personalizada do amigo aparece como a skin padrão para os outros.
- Sem senha de entrada nem criptografia: use só com pessoas de confiança.

### Configuração

`nyx_multiplayer.json`, na pasta de documentos do jogo, guarda a porta (`Port`, padrão 25565), o último endereço, o nome e a conta online: `UseRelay` (padrão `false`; use `true` se tiver o servidor da pasta `server/`), `ServerAddress`, `AccountName` e `AccountPassword` (a senha fica em texto no arquivo).

## Compilar

Pelo GitHub Actions: rode o workflow **Build APK**; o APK sai como artefato. O workflow roda os testes de rede, cria o `Content.zip` a partir de `Survivalcraft.Windows/Content` e compila `Survivalcraft.Android` (net10.0-android).

Localmente é necessário o SDK .NET 10 com o workload `android`, além de gerar `Survivalcraft.Windows/Content.zip`.

### Assinatura do APK

A chave de assinatura não fica mais no repositório. Para todos os APKs saírem com a mesma assinatura (e as atualizações instalarem por cima), cadastre em **Settings → Secrets and variables → Actions**:

| Secret | Conteúdo |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | O arquivo `.keystore` em Base64 |
| `ANDROID_KEY_ALIAS` | Alias da chave |
| `ANDROID_KEYSTORE_PASSWORD` | Senha do keystore |
| `ANDROID_KEY_PASSWORD` | Senha da chave |

Sem esses secrets, o build usa uma chave de depuração temporária e o Android pede para desinstalar a versão anterior antes de instalar a nova.

## Testes

- `dotnet run --project tests/NetTest.csproj`: servidor `server/relay.js` real em loopback (contas, nome tomado, senha errada, 5 amigos baixando o mundo, blocos, queda e reinício do servidor), conexão, envio do mundo (SHA-256), ordem dos pacotes, retransmissão, recusa por versão, saída de jogadores, fechamento pelo host, leitura de endereços e a troca do personagem do host pelo do amigo no `Project.xml`.
- Com a variável `NYX_DEBUG=<arquivo>`, o jogo grava um log de rede e um hash do terreno em volta do ponto de spawn a cada 5 s, para comparar host e cliente.

## Licença

A definir pelo autor.
