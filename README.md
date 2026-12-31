# HWBench

**Trocou a pasta térmica, limpou o PC ou mexeu na curva da ventoinha? O HWBench mostra em números se valeu a pena.**

O HWBench é um programa gratuito para Windows que grava os sensores lidos pelo [HWiNFO](https://www.hwinfo.com/) enquanto você joga ou roda um teste. Você grava uma sessão antes da manutenção e outra depois, e ele mostra quanto cada temperatura mudou, já descontando a diferença de temperatura do ambiente.

![Tela Monitorar com dados simulados](docs/monitorar.png)

## O que ele faz

- **Monitora ao vivo** temperatura, hotspot, uso, consumo, ventoinha e clock da GPU e da CPU, além de todos os outros sensores que o HWiNFO enxerga.
- **Grava sessões** com tempo definido ou livre, com nome, observação e temperatura do ambiente.
- **Identifica o jogo ou teste** que mais usou a placa de vídeo durante a gravação, coloca no registro e avisa se você comparar cargas diferentes.
- **Mostra gráficos** com mínimo, média e máximo dos sensores que você escolher.
- **Compara dois registros** lado a lado e diz se cada temperatura melhorou, piorou ou não teve mudança relevante.
- **Exporta para CSV**, para abrir no Excel ou em outra planilha.
- **Continua em segundo plano**: ao fechar a janela, ele fica ao lado do relógio sem interromper a gravação e usando bem menos memória.
- **Protege a gravação**: não deixa o PC dormir enquanto grava, salva uma cópia a cada minuto e refaz a janela sozinho se ela travar.
- **Atualiza sozinho** pelas releases deste repositório.

Os registros ficam só no seu PC. O programa usa a internet apenas para procurar e baixar atualizações no GitHub, e isso pode ser desligado.

## Instalar

Baixe o `HWBench-Setup.exe` na página de [Releases](https://github.com/luccaforge/HWBench/releases/latest) e abra. Ele instala só para o seu usuário, sem pedir administrador, e já traz o .NET. Requer Windows 10 (1809) ou 11 de 64 bits e o [HWiNFO](https://www.hwinfo.com/).

O instalador não tem assinatura digital, então o SmartScreen pode avisar: clique em **Mais informações** e em **Executar assim mesmo**.

A partir da versão 1.1.0 ele se atualiza sozinho. Quem tem a 1.0.0 precisa baixar o instalador novo uma vez, com o HWBench fechado. Desinstalar mantém os seus registros.

## Usar

1. No HWiNFO, clique com o botão direito no ícone perto do relógio, abra **Settings** e marque **Shared Memory Support** na aba **General / User Interface**. Depois feche o HWiNFO por completo (pelo ícone, não pelo X) e abra de novo. Na versão gratuita essa opção se desliga sozinha a cada 12 horas.
2. Abra o HWBench.
3. Digite um nome e, se quiser, a temperatura do ambiente. Escolha o tempo, inicie o jogo ou teste e clique em **Iniciar gravação**.
4. Depois da manutenção, repita com o mesmo jogo ou teste e o mesmo tempo.
5. Em **Comparar**, escolha os dois registros.

Para uma comparação justa, deixe a peça esquentar alguns minutos antes de gravar e mantenha a mesma curva de ventoinha.

Os registros ficam em `%LOCALAPPDATA%\HWBench\registros`. Se algo der errado, os detalhes ficam em `%LOCALAPPDATA%\HWBench\erros.log`.

Com mais de uma GPU, os destaques e a comparação usam a dedicada. Os sensores das outras continuam na lista.

`HWBench.exe --demo` abre com sensores simulados. `--demo-depois` simula o PC mais frio. Os registros da demonstração ficam separados dos seus.

## Configurações

- **Continuar em segundo plano ao fechar** (ligada): o X só esconde a janela. Clique no ícone ao lado do relógio para voltar. Para encerrar, clique nele com o botão direito e escolha **Sair**. Desligada, o X encerra o programa e salva a gravação em andamento.
- **Atualizar automaticamente** (ligada): procura uma versão nova ao abrir e a cada 6 horas, baixa o instalador e confere o SHA-256 informado pelo GitHub, ao baixar e de novo antes de instalar. A instalação acontece quando você sai do programa ou clica em **Reiniciar e atualizar**, nunca durante uma gravação.

## Como o jogo ou teste é identificado

Durante a gravação, o HWBench consulta a cada 5 segundos quanto cada programa usa a GPU, o mesmo dado do Gerenciador de Tarefas. Fica no registro o que mais usou, se a média passar de 10%. Vídeo e cópia de memória não contam. O nome vem da Steam, do executável ou da janela. Registros de versões anteriores continuam sem essa informação.

## Como a comparação é feita

- Diferença = agora − antes, para mínimo, média e máximo.
- Com o ambiente preenchido nos dois registros, a mudança do ambiente é descontada das temperaturas: `(agora − ambiente agora) − (antes − ambiente antes)`.
- Sensores em °F também funcionam; a temperatura do ambiente é sempre digitada em °C.
- Diferenças menores que 0,5 °C na média aparecem como "sem mudança relevante".

## Desenvolver

Requer o .NET SDK 10 e, para gerar o instalador, o [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
dotnet test
powershell -ExecutionPolicy Bypass -File tools/build-installer.ps1   # testes + dist\HWBench-Setup.exe
```

- `src/HWBench.Core`: leitura da memória compartilhada, gravação, armazenamento e comparação.
- `src/HWBench.App`: janela WPF e interface em `wwwroot` (HTML, CSS e JavaScript em um WebView2). Os gráficos usam [uPlot](https://github.com/leeoniya/uPlot) (MIT).
- `tests`: testes do núcleo e da interface. Os da interface abrem o programa em modo de demonstração por alguns segundos, em uma pasta temporária.
- `installer`: script do Inno Setup. A versão vem de `HWBench.App.csproj`.

Para lançar uma versão, aumente `Version` em `HWBench.App.csproj`, gere o instalador e publique a release. Os testes também rodam no GitHub a cada envio. A tag precisa ser `v` mais a mesma versão, e o arquivo precisa se chamar `HWBench-Setup.exe`: é assim que o programa instalado encontra a atualização.

```powershell
gh release create v1.4.0 dist/HWBench-Setup.exe --title "HWBench 1.4.0" --notes "O que mudou"
```
