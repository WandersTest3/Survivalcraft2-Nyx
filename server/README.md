# Servidor Nyx (contas + repasse)

Servidor pequeno (Node.js, sem dependências) que:

- guarda contas (nome + senha; o primeiro a usar um nome fica dono dele);
- liga o host aos amigos pela internet: o celular do host abre uma conexão de saída para o servidor, e os amigos entram pelo **nome** do host, sem IP, sem VPN e sem estar no mesmo Wi-Fi.

O servidor só repassa bytes. O mundo e o jogo continuam rodando nos celulares.

## Instalar na Oracle Cloud (Always Free), só pelo celular

1. Crie a conta em cloud.oracle.com (pede cartão só para verificação; o plano Always Free não cobra). Escolha a região **Brazil Southeast (Vinhedo)** ou **Brazil East (São Paulo)** para ter menos atraso. A região não pode ser trocada depois.
2. Menu → Compute → Instances → **Create instance**.
   - Image: **Ubuntu 22.04** (ou 24.04).
   - Shape: uma das marcadas "Always Free eligible" (`VM.Standard.E2.1.Micro` ou `VM.Standard.A1.Flex` com 1 OCPU e 6 GB).
   - Rede: deixe **Assign a public IPv4 address** ligado.
   - SSH keys: escolha "Generate a key pair" (não vai precisar usar).
   - **Show advanced options → Management → Cloud-init script**: cole o conteúdo do arquivo `cloud-init.sh` desta pasta (ou use "Choose cloud-init script file").
3. Depois que a instância estiver "Running", anote o **Public IP address**.
4. Libere a porta: Instance details → Subnet → Security Lists → Default Security List → **Add Ingress Rules**: Source CIDR `0.0.0.0/0`, IP Protocol `TCP`, Destination Port Range `25570`.
5. Espere 2 a 3 minutos (a instalação roda sozinha na primeira inicialização). O endereço do servidor é `IP_PUBLICO:25570`.

Teste rápido: no navegador do celular o endereço não abre (não é HTTP); o teste real é pelo jogo.

## No jogo

- **Dono do mundo:** abra o mundo → Pausar → Multijogador → **Configurar conta online**. Digite o endereço do servidor, o nome do mundo (o primeiro que usar o nome fica com ele) e uma senha. Depois toque em **Copiar código online** e mande o código (`nome@IP:25570`) aos amigos.
- **Amigos:** menu principal → **Entrar em um mundo** → colar o código. A primeira vez salva o servidor; depois basta digitar só o nome.

## Detalhes

- Nome: 3 a 16 letras, números ou `_`, sem diferenciar maiúsculas e minúsculas.
- A senha não é enviada: o jogo envia um hash dela, e o servidor guarda esse hash passado por scrypt. Mesmo assim, o tráfego não é criptografado e a senha fica salva no `nyx_multiplayer.json` do aparelho. Use uma senha que você não usa em outro lugar.
- Cada host aceita até 8 conexões (limite do jogo), 30 mundos abertos ao mesmo tempo e 500 contas. Dá para mudar com as variáveis `NYX_MAX_PIPES`, `NYX_MAX_HOSTS` e `NYX_MAX_ACCOUNTS`.
- 8 tentativas de senha errada bloqueiam o IP por 10 minutos.
- Contas ficam em `/opt/nyx-relay/accounts.json`. Faça cópia desse arquivo se não quiser perder os nomes.
- Rodar em qualquer máquina: `node relay.js` (variáveis `NYX_PORT`, padrão 25570, e `NYX_DATA`). Depois de editar `relay.js`, rode `bash build-cloud-init.sh` para regenerar o `cloud-init.sh`.
