# HWBench

Grava os sensores do HWiNFO, mostra gráfico com mínimo, média e máximo e compara dois registros, por exemplo antes e depois de trocar a pasta térmica.

## Instalar

Baixe o `HWBench-Setup.exe` na página de [Releases](https://github.com/luccaforge/HWBench/releases/latest) e abra. Ele instala só para o seu usuário, sem pedir administrador, e já traz o .NET. Requer Windows 10 (1809) ou 11 de 64 bits e o [HWiNFO](https://www.hwinfo.com/).

O instalador não tem assinatura digital, então o SmartScreen pode avisar: clique em **Mais informações** e em **Executar assim mesmo**.

Para atualizar, feche o HWBench e abra o instalador novo. Desinstalar mantém os seus registros.

## Usar

1. No HWiNFO, clique com o botão direito no ícone perto do relógio, abra **Settings** e marque **Shared Memory Support** na aba **General / User Interface**. Depois feche o HWiNFO por completo (pelo ícone, não pelo X) e abra de novo. Na versão gratuita essa opção se desliga sozinha a cada 12 horas.
2. Abra o HWBench.
3. Digite um nome e, se quiser, a temperatura do ambiente. Escolha o tempo, inicie o jogo ou teste e clique em **Iniciar gravação**.
4. Depois da manutenção, repita com o mesmo jogo ou teste e o mesmo tempo.
5. Em **Comparar**, escolha os dois registros.

Para uma comparação justa, deixe a peça esquentar alguns minutos antes de gravar e mantenha a mesma curva de ventoinha.

Os registros ficam em `%LOCALAPPDATA%\HWBench\registros`.

`HWBench.exe --demo` abre com sensores simulados. `--demo-depois` simula o PC mais frio. Os registros da demonstração ficam separados dos seus.

## Como a comparação é feita

- Diferença = agora − antes, para mínimo, média e máximo.
- Com o ambiente preenchido nos dois registros, a mudança do ambiente é descontada das temperaturas: `(agora − ambiente agora) − (antes − ambiente antes)`.
- Diferenças menores que 0,5 °C na média aparecem como "sem mudança relevante".

## Desenvolver

Requer o .NET SDK 10 e, para gerar o instalador, o [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
dotnet test
powershell -ExecutionPolicy Bypass -File tools/build-installer.ps1   # testes + dist\HWBench-Setup.exe
```

- `src/HWBench.Core`: leitura da memória compartilhada, gravação, armazenamento e comparação.
- `src/HWBench.App`: janela WPF e interface em `wwwroot` (HTML, CSS e JavaScript em um WebView2). Os gráficos usam [uPlot](https://github.com/leeoniya/uPlot) (MIT).
- `installer`: script do Inno Setup. A versão vem de `HWBench.App.csproj`.
