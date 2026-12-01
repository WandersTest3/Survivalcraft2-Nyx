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

1. **Host:** abra um mundo, toque em **Pausar → Multijogador**. O mundo é aberto na rede e o jogo também abre um acesso pela internet, que aparece como endereço curto (ex.: `bore.pub:41234`). Toque em **Copiar endereço da internet** e mande para os amigos. Para quem está no mesmo Wi-Fi há também **Copiar endereço do Wi-Fi** (ex.: `192.168.0.10:25565`).
2. **Amigos:** no menu principal, toque em **Entrar em um mundo**, cole o endereço e toque em OK. O mundo do host é baixado e carregado.
3. Na primeira vez, o amigo cria o personagem. Nas próximas, volta com o mesmo personagem, inventário e posição.

O endereço da internet funciona de qualquer rede, inclusive dados móveis, sem liberar porta no roteador. O endereço do Wi-Fi só funciona na mesma rede.

### Acesso pela internet (túnel)

O jogo usa o protocolo do [bore](https://github.com/ekzhang/bore), implementado em `BoreTunnel.cs`. O celular do host abre uma conexão de saída para o servidor de túnel, que reserva uma porta pública e repassa para o host as conexões dos amigos. O servidor padrão é o `bore.pub`, público e gratuito, que sorteia a porta (por isso o endereço muda a cada vez que o mundo é aberto; se a conexão cair, o jogo tenta reabrir a mesma porta). O servidor de túnel vê o tráfego, que não é criptografado.

Para ter um endereço próprio, como `survivalcraft2.host:PORTA`, você precisa registrar o domínio e rodar o servidor oficial do bore (`bore server`, porta de controle 7835 e as portas públicas liberadas) em uma máquina com IP público, apontando o domínio para ela. Depois coloque o domínio em `RelayHost` no `nyx_multiplayer.json` (e a senha em `RelaySecret`, se usar `--secret`). Os amigos só colam o endereço. Para desligar o acesso pela internet, use `"UseRelay": false`.

Atenção: quem souber o endereço entra no mundo, e o jogo não tem senha de entrada. Compartilhe o endereço só com quem confia.

No menu **Multijogador** do jogo também há **Enviar mensagem** (chat) e **Fechar para a rede**.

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

`nyx_multiplayer.json`, na pasta de documentos do jogo, guarda a porta (`Port`, padrão 25565; se estiver ocupada o host usa a próxima livre), o último endereço usado, o nome e o túnel: `UseRelay` (padrão `true`), `RelayHost` (padrão `bore.pub`) e `RelaySecret` (padrão vazio).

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

- `dotnet run --project tests/NetTest.csproj`: túnel (servidor simulado, com e sem senha; com o `bore` real se a variável `BORE_BIN` apontar para o executável), conexão, envio do mundo (SHA-256), ordem dos pacotes, retransmissão, recusa por versão, saída de jogadores, fechamento pelo host, leitura de endereços e a troca do personagem do host pelo do amigo no `Project.xml`.
- Com a variável `NYX_DEBUG=<arquivo>`, o jogo grava um log de rede e um hash do terreno em volta do ponto de spawn a cada 5 s, para comparar host e cliente.

## Licença

A definir pelo autor.
