namespace Trakt.Data.Repositories;

public interface IRepository<T>
{
    T? GetById(string id);
    IEnumerable<T> GetAll();
    void Insert(T entity);
    void InsertMany(IEnumerable<T> entities);
    bool Update(T entity);
    int Upsert(T entity);
    int UpsertMany(IEnumerable<T> entities);
    int Count();
}
