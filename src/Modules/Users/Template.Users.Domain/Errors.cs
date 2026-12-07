using Template.SharedKernel;

namespace Template.Users.Domain;

public static class UserErrors
{
    public static Error NotFound(Guid id) => Error.NotFound("user.not_found", $"Usuário {id} não encontrado.");
    public static readonly Error EmailRequired = Error.Validation("user.email_required", "E-mail é obrigatório.");
    public static readonly Error EmailInvalid = Error.Validation("user.email_invalid", "E-mail inválido.");
    public static readonly Error EmailAlreadyInUse = Error.Conflict("user.email_in_use", "E-mail já cadastrado.");
    public static readonly Error NameRequired = Error.Validation("user.name_required", "Nome é obrigatório.");
    public static readonly Error NameTooLong = Error.Validation("user.name_too_long", "Nome excede 150 caracteres.");
    public static readonly Error PasswordTooShort = Error.Validation("user.password_too_short", $"Senha deve ter ao menos {PasswordPolicy.MinLength} caracteres.");
    public static readonly Error PasswordTooLong = Error.Validation("user.password_too_long", $"Senha deve ter no máximo {PasswordPolicy.MaxLength} caracteres.");
    public static readonly Error PasswordTooWeak = Error.Validation("user.password_too_weak", "Senha deve conter letra maiúscula, minúscula e número.");
    public static readonly Error PasswordReused = Error.Validation("user.password_reused", "A nova senha deve ser diferente da atual.");

    // Mensagem única para credencial inválida: não revela se o e-mail existe.
    public static readonly Error InvalidCredentials = Error.Validation("user.invalid_credentials", "E-mail ou senha inválidos.");
    public static Error Locked(DateTimeOffset until) => Error.Conflict("user.locked", $"Usuário bloqueado até {until:u} por excesso de tentativas.");
    public static readonly Error NotVerified = Error.Conflict("user.not_verified", "E-mail ainda não verificado.");
    public static readonly Error Deactivated = Error.Conflict("user.deactivated", "Usuário desativado.");
    public static readonly Error AlreadyVerified = Error.Conflict("user.already_verified", "E-mail já verificado.");
    public static readonly Error InvalidToken = Error.Validation("user.invalid_token", "Token inválido ou expirado.");
    public static Error InvalidTransition(UserStatus from, string action) =>
        Error.Conflict("user.invalid_transition", $"Não é possível {action} um usuário com status {from}.");

    public static readonly Error RoleAlreadyAssigned = Error.Conflict("user.role_already_assigned", "Papel já atribuído ao usuário.");
    public static readonly Error RoleNotAssigned = Error.NotFound("user.role_not_assigned", "Papel não está atribuído ao usuário.");
    public static readonly Error RoleFromOtherTenant = Error.Validation("user.role_other_tenant", "Papel pertence a outro tenant.");
    public static readonly Error CannotDeactivateSelf = Error.Validation("user.self_deactivate", "Você não pode desativar a própria conta.");
}

public static class RoleErrors
{
    public static Error NotFound(Guid id) => Error.NotFound("role.not_found", $"Papel {id} não encontrado.");
    public static readonly Error NameRequired = Error.Validation("role.name_required", "Nome do papel é obrigatório.");
    public static readonly Error NameInvalid = Error.Validation("role.name_invalid", "Nome do papel deve ter até 50 caracteres: letras, números, '-' ou '_'.");
    public static readonly Error NameAlreadyInUse = Error.Conflict("role.name_in_use", "Já existe um papel com este nome.");
}
