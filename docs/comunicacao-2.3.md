# Comunicação local 2.3

O servidor hospedado fica desabilitado sem FGUARD_PIPE_SERVER_SID e FGUARD_PIPE_CLIENT_SID. A configuração deve vir do ambiente confiável de implantação. Use conta dedicada ao serviço, preferencialmente identidade virtual exclusiva. Não reutilize contas compartilhadas. O cliente recebe o SID esperado por configuração confiável. Não aceite esse valor da mensagem ou de descoberta pelo próprio pipe.

A criação exige primeira instância, DACL protegida, cliente específico e rejeição de conexões remotas. O cliente consulta o PID fornecido pelo Windows, abre o token do processo e compara o SID com a identidade dedicada fixada. PID e caminho isolados não autenticam o servidor. Um processo sob a mesma conta dedicada continua dentro da fronteira de confiança. Se a leitura do token não for permitida, a conexão falha fechada. A implantação deve validar essa leitura sem ampliar permissões do banco ou conceder privilégios gerais. O cliente usa nível de identificação para evitar delegar credenciais ao servidor. A identidade do cliente é capturada por RunAsClient após a leitura e a impersonação termina antes do acesso ao banco.

O protocolo usa comprimento de 4 bytes em ordem de rede, até 65536 bytes, operações explícitas e versão 1. Uma conexão é atendida por vez, com prazo de 10 segundos. Timeout após envio retorna resultado desconhecido. Consulte o mesmo RequestId após reconectar. O cliente não repete comandos automaticamente.

O servidor exige schema 2.2 existente e nunca migra o banco. O Worker atual ainda reconcilia a projeção legada, portanto o canal de produção aceita apenas consulta de resultado autorizada. Mutações ficam desativadas até integrar a reconciliação à outbox e retirar os caminhos legados de escrita. A política de produto de autocontrole permanece pendente.

## Validação de implantação

Em VM isolada, use contas distintas para serviço e cliente autorizado. Verifique rejeição de conta não autorizada, conexão remota, criação prévia de pipe falso e servidor sob outra identidade. Confirme acesso ao token do serviço pelo cliente sem elevação. Teste parada durante envio e consulta posterior. Use banco temporário e backup consistente antes de qualquer migração operacional.

Referências oficiais da Microsoft

- https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights
- https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getnamedpipeserverprocessid
