using MediatR;

using Microsoft.Extensions.Logging;

using QuizNova.Application.Common.Caching;
using QuizNova.Application.Common.Errors;
using QuizNova.Application.Common.Interfaces;
using QuizNova.Application.Features.Admins.DTOs;
using QuizNova.Application.Features.Admins.Mappers;
using QuizNova.Domain.Common.Results;
using QuizNova.Domain.Entities.Identity;
using QuizNova.Domain.Entities.Users.Admins;
using QuizNova.Domain.Entities.Users.UserPersonalInformation;

namespace QuizNova.Application.Features.Admins.Commands.CreateAdmin;

public sealed class CreateAdminCommandHandler(
    IMongoDbContext mongoContext,
    IAuthService authService,
    ILogger<CreateAdminCommandHandler> logger,
    ICacheInvalidator cacheInvalidator,
    IUser currentUser)
    : IRequestHandler<CreateAdminCommand, Result<AdminDto>>
{
    public async Task<Result<AdminDto>> Handle(CreateAdminCommand request, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(currentUser.Id) || !Guid.TryParse(currentUser.Id, out var currentUserId))
        {
            return ApplicationErrors.UserIdClaimInvalid;
        }

        var isExecutingUserAdmin = await mongoContext.Users
            .Find(u => u.Id == currentUserId && u is Admin)
            .AnyAsync(ct);

        if (!isExecutingUserAdmin)
        {
            return ApplicationErrors.AdminNotFound(currentUserId);
        }

        logger.LogInformation("Creating admin with email: {Email}", request.PersonalInformation.Email);

        if (!Enum.TryParse<UserRole>(request.Role, true, out var role))
        {
            logger.LogWarning("Admin creation failed: Invalid role {Role}", request.Role);
            return ApplicationErrors.UserRoleInvalid(request.Role);
        }

        if (role != UserRole.Admin)
        {
            logger.LogWarning("Admin creation failed: Role {Role} is not Admin", request.Role);
            return ApplicationErrors.CreateAdminRoleInvalid(request.Role);
        }

        if (await mongoContext.Users.CountDocumentsAsync(
                u => u.PersonalInformation.Email == request.PersonalInformation.Email,
                cancellationToken: ct) > 0)
        {
            logger.LogWarning("Admin creation failed: Email {Email} already exists", request.PersonalInformation.Email);
            return ApplicationErrors.UserEmailAlreadyExists(request.PersonalInformation.Email);
        }

        if (await mongoContext.Users.CountDocumentsAsync(
                u => u.PersonalInformation.PhoneNumber == request.PersonalInformation.PhoneNumber,
                cancellationToken: ct) > 0)
        {
            logger.LogWarning("Admin creation failed: Phone number {PhoneNumber} already exists", request.PersonalInformation.PhoneNumber);
            return ApplicationErrors.UserPhoneNumberAlreadyExists(request.PersonalInformation.PhoneNumber);
        }

        var identityResult = await authService.RegisterUserAsync(
            request.PersonalInformation.Email,
            request.Password,
            nameof(UserRole.Admin));

        if (identityResult.IsError)
        {
            logger.LogWarning("Admin creation failed: Error registering identity user. Error: {ErrorDescription}",
                identityResult.TopError.Description);
            return identityResult.Errors;
        }

        var userId = Guid.Parse(identityResult.Value);

        var personalInformationResult = PersonalInformation.Create(
            request.PersonalInformation.Name,
            request.PersonalInformation.Email,
            request.PersonalInformation.PhoneNumber);

        if (personalInformationResult.IsError)
        {
            logger.LogWarning("Admin creation failed: Error creating personal information. Error: {ErrorDescription}",
                personalInformationResult.TopError.Description);
            return personalInformationResult.TopError;
        }

        var createAdminResult = Admin.Create(
            userId,
            personalInformationResult.Value);

        if (createAdminResult.IsError)
        {
            logger.LogWarning("Admin creation failed: Error creating admin entity. Error: {ErrorDescription}",
                createAdminResult.TopError.Description);
            return createAdminResult.TopError;
        }

        await mongoContext.Users.InsertOneAsync(createAdminResult.Value, cancellationToken: ct);
        await cacheInvalidator.InvalidateAsync([CacheTags.Admins], ct);

        logger.LogInformation("Successfully created admin {AdminId} with email {Email}", createAdminResult.Value.Id,
            request.PersonalInformation.Email);

        return createAdminResult.Value.ToAdminDto();
    }
}
