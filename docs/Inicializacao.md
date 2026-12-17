# Inicialização do FGuard

Exporte a composição do After Effects como MP4 com H.264. Coloque o arquivo em
`FGuard.App/Assets/Startup.mp4`. O projeto copia o vídeo para a saída e publicação.
Use a mesma proporção da composição para evitar barras na janela. A reprodução
preserva a proporção e os elementos renderizados. Sem o vídeo, o aplicativo mostra
uma tela alternativa com o ícone, nome e indicador animado.

A consulta de atualização ocorre em paralelo à animação. Falhas de rede não
impedem a abertura. A verificação usa a API de releases do GitHub e tem timeout
de cinco segundos. O vídeo termina antes da abertura da janela principal.
Se a mídia falhar, a tela alternativa é exibida.

## Publicar uma versão

1. Atualize `Version` em `FGuard.App/FGuard.App.csproj`, por exemplo `0.2.0`.
2. Compile e valide a versão.
3. Crie uma release pública em `piveti/FGuard` com a tag `v0.2.0`.
4. Anexe o instalador ou pacote publicado à release.

O verificador consulta `https://api.github.com/repos/piveti/FGuard/releases/latest`
e compara a tag com a versão do assembly local. Tags devem usar números separados
por pontos, com prefixo opcional v. Releases preliminares não são selecionadas
por esse endpoint. Um repositório privado exige autenticação, ainda não implementada.
O aviso abre a página da release após confirmação. Não há instalação automática.

## Texto na animação

Texto renderizado no MP4 permanece como foi exportado. Para atualizar esse texto
dinamicamente durante o vídeo, exporte a animação sem o texto e sobreponha um
TextBlock na janela WPF. A tela alternativa já usa texto nativo.
