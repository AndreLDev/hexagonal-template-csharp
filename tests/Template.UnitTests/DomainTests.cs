using Template.SharedKernel;
using Template.Users.Domain;

namespace Template.UnitTests;

// Testes de domínio puro: sem banco, sem DI, sem mocks. Rodam em milissegundos.
// O hash de senha é um detalhe do adapter, então aqui ele é só um valor opaco.

public sealed class EmailTests
{
    [Theory]
    [InlineData("  Ana@Exemplo.COM ", "ana@exemplo.com")]
    [InlineData("joao.silva+erp@empresa.com.br", "joao.silva+erp@empresa.com.br")]
    public void Email_valido_e_normalizado(string raw, string expected) =>
        Assert.Equal(expected, Email.Create(raw).Value.Value);

    [Theory]
    [InlineData("")]
    [InlineData("sem-arroba")]
    [InlineData("a@b")]
    [InlineData("a@@b.com")]
    [InlineData("a b@c.com")]
    [InlineData("a@b.com.")]
    public void Email_invalido_e_rejeitado(string raw) => Assert.True(Email.Create(raw).IsFailure);
}

public sealed class PasswordPolicyTests
{
    [Theory]
    [InlineData("Curta1", "user.password_too_short")]
    [InlineData("semmaiuscula1", "user.password_too_weak")]
    [InlineData("SEMMINUSCULA1", "user.password_too_weak")]
    [InlineData("SemNumeroAqui", "user.password_too_weak")]
    public void Senha_fraca_e_rejeitada(string password, string code) =>
        Assert.Equal(code, PasswordPolicy.Validate(password).Error.Code);

    [Fact]
    public void Senha_forte_e_aceita() => Assert.True(PasswordPolicy.Validate("SenhaForte123").IsSuccess);
}

public sealed class UserTests
{
    private static readonly TenantId Tenant = new(Guid.NewGuid());
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly PasswordHash Hash = new("hash-opaco");
    private const string VerificationToken = "token-de-verificacao";

    private static User NewUser() =>
        User.Register(new UserId(Guid.NewGuid()), Tenant, Email.Create("ana@exemplo.com").Value, "Ana Souza",
            Hash, Guid.NewGuid(), VerificationToken, Now).Value;

    private static User ActiveUser()
    {
        var user = NewUser();
        user.VerifyEmail(VerificationToken, Now);
        user.ClearDomainEvents();
        return user;
    }

    [Fact]
    public void Cadastro_inicia_pendente_com_token_guardado_como_hash()
    {
        var user = NewUser();

        Assert.Equal(UserStatus.PendingVerification, user.Status);
        var token = Assert.Single(user.Tokens);
        Assert.Equal(TokenPurpose.EmailVerification, token.Purpose);
        Assert.NotEqual(VerificationToken, token.TokenHash);
        Assert.Equal(TokenHash.Of(VerificationToken), token.TokenHash);
        Assert.IsType<UserRegistered>(Assert.Single(user.DomainEvents));
    }

    [Fact]
    public void Cadastro_sem_nome_falha() =>
        Assert.Equal(UserErrors.NameRequired, User.Register(new UserId(Guid.NewGuid()), Tenant,
            Email.Create("a@b.com").Value, "  ", Hash, Guid.NewGuid(), "t", Now).Error);

    [Fact]
    public void Verificar_email_com_token_correto_ativa_o_usuario()
    {
        var user = NewUser();
        Assert.True(user.VerifyEmail(VerificationToken, Now.AddHours(1)).IsSuccess);
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.NotNull(user.EmailVerifiedAt);
    }

    [Fact]
    public void Token_de_verificacao_expira_em_24h()
    {
        var user = NewUser();
        Assert.Equal(UserErrors.InvalidToken, user.VerifyEmail(VerificationToken, Now.AddHours(25)).Error);
    }

    [Fact]
    public void Token_errado_nao_verifica() =>
        Assert.Equal(UserErrors.InvalidToken, NewUser().VerifyEmail("outro", Now).Error);

    [Fact]
    public void Usuario_pendente_nao_faz_login_mesmo_com_senha_certa() =>
        Assert.Equal(UserErrors.NotVerified, NewUser().RegisterLoginAttempt(passwordMatches: true, Now).Error);

    [Fact]
    public void Login_com_sucesso_registra_data_e_zera_tentativas()
    {
        var user = ActiveUser();
        user.RegisterLoginAttempt(false, Now);
        Assert.True(user.RegisterLoginAttempt(true, Now).IsSuccess);

        Assert.Equal(0, user.FailedLoginAttempts);
        Assert.Equal(Now, user.LastLoginAt);
    }

    [Fact]
    public void Cinco_senhas_erradas_bloqueiam_por_15_minutos()
    {
        var user = ActiveUser();
        for (var i = 0; i < User.MaxFailedLogins; i++)
            Assert.Equal(UserErrors.InvalidCredentials, user.RegisterLoginAttempt(false, Now).Error);

        Assert.True(user.IsLocked(Now));
        Assert.Contains(user.DomainEvents, e => e is UserLockedOut);

        // Bloqueado: nem a senha certa entra.
        Assert.Equal("user.locked", user.RegisterLoginAttempt(true, Now.AddMinutes(14)).Error.Code);
        // Passado o tempo, entra normalmente.
        Assert.True(user.RegisterLoginAttempt(true, Now.AddMinutes(16)).IsSuccess);
    }

    [Fact]
    public void Trocar_senha_exige_senha_atual_e_senha_nova_diferente()
    {
        var user = ActiveUser();
        Assert.Equal(UserErrors.InvalidCredentials, user.ChangePassword(false, false, new("novo"), Now).Error);
        Assert.Equal(UserErrors.PasswordReused, user.ChangePassword(true, true, new("novo"), Now).Error);
        Assert.True(user.ChangePassword(true, false, new("novo"), Now).IsSuccess);
        Assert.Equal("novo", user.PasswordHash.Value);
    }

    [Fact]
    public void Reset_de_senha_usa_token_uma_unica_vez_e_desbloqueia()
    {
        var user = ActiveUser();
        for (var i = 0; i < User.MaxFailedLogins; i++)
            user.RegisterLoginAttempt(false, Now);

        user.RequestPasswordReset(Guid.NewGuid(), "reset-1", Now);
        Assert.True(user.ResetPassword("reset-1", new("novo"), Now.AddMinutes(10)).IsSuccess);
        Assert.False(user.IsLocked(Now.AddMinutes(10)));
        Assert.Equal(UserErrors.InvalidToken, user.ResetPassword("reset-1", new("outro"), Now.AddMinutes(11)).Error);
    }

    [Fact]
    public void Novo_pedido_de_reset_invalida_o_anterior()
    {
        var user = ActiveUser();
        user.RequestPasswordReset(Guid.NewGuid(), "reset-1", Now);
        user.RequestPasswordReset(Guid.NewGuid(), "reset-2", Now);

        Assert.Equal(UserErrors.InvalidToken, user.ResetPassword("reset-1", new("x"), Now).Error);
        Assert.True(user.ResetPassword("reset-2", new("x"), Now).IsSuccess);
    }

    [Fact]
    public void Token_de_reset_expira_em_1h()
    {
        var user = ActiveUser();
        user.RequestPasswordReset(Guid.NewGuid(), "reset-1", Now);
        Assert.Equal(UserErrors.InvalidToken, user.ResetPassword("reset-1", new("x"), Now.AddMinutes(61)).Error);
    }

    [Fact]
    public void Desativado_nao_faz_login_e_reativacao_restaura_status_anterior()
    {
        var user = ActiveUser();
        user.Deactivate(Now);
        Assert.Equal(UserErrors.Deactivated, user.RegisterLoginAttempt(true, Now).Error);
        Assert.Equal(ErrorType.Conflict, user.Deactivate(Now).Error.Type);

        user.Reactivate(Now);
        Assert.Equal(UserStatus.Active, user.Status);
    }

    [Fact]
    public void Papel_nao_pode_ser_atribuido_duas_vezes_nem_vir_de_outro_tenant()
    {
        var user = ActiveUser();
        var admin = Role.Create(new RoleId(Guid.NewGuid()), Tenant, "Admin", null, Now).Value;
        var foreign = Role.Create(new RoleId(Guid.NewGuid()), new TenantId(Guid.NewGuid()), "admin", null, Now).Value;

        Assert.True(user.AssignRole(admin, Now).IsSuccess);
        Assert.Equal(UserErrors.RoleAlreadyAssigned, user.AssignRole(admin, Now).Error);
        Assert.Equal(UserErrors.RoleFromOtherTenant, user.AssignRole(foreign, Now).Error);

        Assert.True(user.RevokeRole(admin.Id, Now).IsSuccess);
        Assert.Equal(UserErrors.RoleNotAssigned, user.RevokeRole(admin.Id, Now).Error);
    }

    [Fact]
    public void Sessoes_abertas_caem_ao_trocar_senha_desativar_ou_perder_papel()
    {
        var login = Now.ToUnixTimeSeconds();
        var later = Now.AddMinutes(5);

        var user = ActiveUser();
        Assert.True(user.AcceptsSession(login));
        Assert.True(user.ChangePassword(true, false, new PasswordHash("nova"), later).IsSuccess);
        Assert.False(user.AcceptsSession(login));                  // token antigo deixa de valer
        Assert.True(user.AcceptsSession(later.ToUnixTimeSeconds())); // login novo vale

        var role = Role.Create(new RoleId(Guid.NewGuid()), Tenant, "vendas", null, Now).Value;
        user.AssignRole(role, later);
        var evenLater = later.AddMinutes(5);
        Assert.True(user.RevokeRole(role.Id, evenLater).IsSuccess);
        Assert.False(user.AcceptsSession(later.ToUnixTimeSeconds()));

        Assert.True(user.Deactivate(evenLater).IsSuccess);
        Assert.False(user.AcceptsSession(evenLater.AddMinutes(1).ToUnixTimeSeconds())); // desativado: nenhuma vale
        Assert.False(NewUser().AcceptsSession(login));                                    // pendente também não
    }
}

public sealed class RoleTests
{
    [Theory]
    [InlineData(" Financeiro ", "financeiro")]
    [InlineData("super_admin", "super_admin")]
    public void Nome_do_papel_e_normalizado(string raw, string expected) =>
        Assert.Equal(expected, Role.NormalizeName(raw).Value);

    [Theory]
    [InlineData("")]
    [InlineData("com espaço")]
    [InlineData("acentuação")]
    public void Nome_invalido_e_rejeitado(string raw) => Assert.True(Role.NormalizeName(raw).IsFailure);
}
