namespace HWBench.Core;

/// <summary>Traduz os erros do Windows e do .NET, que chegam em inglês, para algo que o usuário consiga resolver.</summary>
public static class ErrorText
{
    public static string Of(Exception e) => e switch
    {
        // As mensagens destes tipos são escritas pelo próprio HWBench.
        InvalidOperationException or ArgumentException or InvalidDataException => e.Message,
        UnauthorizedAccessException => "O Windows não permitiu acessar o arquivo ou a pasta.",
        FileNotFoundException or DirectoryNotFoundException => "O arquivo ou a pasta não existe mais.",
        IOException => (e.HResult & 0xFFFF) switch
        {
            32 or 33 => "O arquivo está aberto em outro programa. Feche-o e tente de novo.",
            39 or 112 => "Não há espaço livre no disco.",
            _ => "O Windows não conseguiu ler ou gravar o arquivo.",
        },
        _ => $"Erro inesperado ({e.GetType().Name}).",
    };
}
