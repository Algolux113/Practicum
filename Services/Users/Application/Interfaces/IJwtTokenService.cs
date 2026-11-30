using Practicum.Users.Domain.Models;

namespace Practicum.Users.Application.Interfaces;

public interface IJwtTokenService
{
    string GenerateToken(User user);
}
