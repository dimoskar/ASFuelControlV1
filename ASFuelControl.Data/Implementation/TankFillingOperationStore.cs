using System;
using System.Data;
using System.Data.SqlClient;
using ASFuelControl.Common.Sales;

namespace ASFuelControl.Data.Implementation
{
    public partial class TankFillingOperationStore
    {
        private readonly string connectionString;

        public TankFillingOperationStore(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new ArgumentException("A database connection string is required.", "connectionString");
            }
            this.connectionString = connectionString;
        }

        public void Save(TankFillingOperation operation)
        {
            if (operation == null)
            {
                throw new ArgumentNullException("operation");
            }
            if (operation.OperationId == Guid.Empty)
            {
                throw new InvalidOperationException("A tank filling operation must have a stable operation id.");
            }
            if (operation.TankId == Guid.Empty)
            {
                throw new InvalidOperationException("A tank filling operation must identify its tank.");
            }

            using (SqlConnection connection = new SqlConnection(this.connectionString))
            {
                connection.Open();
                using (SqlTransaction transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    try
                    {
                        Guid existingOperationId = this.GetOperationIdForTank(connection, transaction, operation.TankId);
                        if (existingOperationId != Guid.Empty && existingOperationId != operation.OperationId)
                        {
                            string message = string.Format("Tank {0} already has active filling operation {1}.", operation.TankId, existingOperationId);
                            throw new InvalidOperationException(message);
                        }

                        bool exists = this.OperationExists(connection, transaction, operation.OperationId);
                        if (exists)
                        {
                            this.Update(connection, transaction, operation);
                        }
                        else
                        {
                            if (operation.InvoiceLineId != Guid.Empty)
                            {
                                const string check = "SELECT DeliveryGroupId FROM dbo.InvoiceLine WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceLineId=@id";
                                using (var command = new SqlCommand(check, connection, transaction))
                                {
                                    command.Parameters.AddWithValue("@id", operation.InvoiceLineId);
                                    if (command.ExecuteScalar() is Guid)
                                        throw new InvalidOperationException("Η γραμμή παραστατικού έχει δεσμευθεί για παραλαβή.");
                                }
                            }
                            this.Insert(connection, transaction, operation);
                        }
                        transaction.Commit();
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        public TankFillingOperation GetByTank(Guid tankId)
        {
            const string sql = "SELECT TOP 1 * FROM dbo.TankFillingOperation WHERE TankId = @TankId";
            using (SqlConnection connection = new SqlConnection(this.connectionString))
            using (SqlCommand command = new SqlCommand(sql, connection))
            {
                this.AddParameter(command, "@TankId", SqlDbType.UniqueIdentifier, tankId);
                connection.Open();
                using (SqlDataReader reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                    {
                        return null;
                    }
                    TankFillingOperation operation = this.ReadOperation(reader);
                    return operation;
                }
            }
        }

        public void Delete(Guid operationId)
        {
            const string sql = "DELETE FROM dbo.TankFillingOperation WHERE OperationId = @OperationId";
            using (SqlConnection connection = new SqlConnection(this.connectionString))
            using (SqlCommand command = new SqlCommand(sql, connection))
            {
                this.AddParameter(command, "@OperationId", SqlDbType.UniqueIdentifier, operationId);
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        public void RecordError(Guid operationId, string error)
        {
            const string sql = "UPDATE dbo.TankFillingOperation SET State = @State, LastError = @LastError, UpdatedUtc = GETUTCDATE() WHERE OperationId = @OperationId";
            using (SqlConnection connection = new SqlConnection(this.connectionString))
            using (SqlCommand command = new SqlCommand(sql, connection))
            {
                this.AddParameter(command, "@OperationId", SqlDbType.UniqueIdentifier, operationId);
                this.AddParameter(command, "@State", SqlDbType.Int, (int)TankFillingOperationState.NeedsOperatorAction);
                object lastError = this.TrimError(error);
                this.AddParameter(command, "@LastError", SqlDbType.NVarChar, lastError);
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        private bool OperationExists(SqlConnection connection, SqlTransaction transaction, Guid operationId)
        {
            const string sql = "SELECT COUNT(1) FROM dbo.TankFillingOperation WITH (UPDLOCK, HOLDLOCK) WHERE OperationId = @OperationId";
            using (SqlCommand command = new SqlCommand(sql, connection, transaction))
            {
                this.AddParameter(command, "@OperationId", SqlDbType.UniqueIdentifier, operationId);
                object result = command.ExecuteScalar();
                int count = Convert.ToInt32(result);
                return count > 0;
            }
        }

        private Guid GetOperationIdForTank(SqlConnection connection, SqlTransaction transaction, Guid tankId)
        {
            const string sql = "SELECT OperationId FROM dbo.TankFillingOperation WITH (UPDLOCK, HOLDLOCK) WHERE TankId = @TankId";
            using (SqlCommand command = new SqlCommand(sql, connection, transaction))
            {
                this.AddParameter(command, "@TankId", SqlDbType.UniqueIdentifier, tankId);
                object result = command.ExecuteScalar();
                if (result == null || result == DBNull.Value)
                {
                    return Guid.Empty;
                }
                return (Guid)result;
            }
        }

        private void Insert(SqlConnection connection, SqlTransaction transaction, TankFillingOperation operation)
        {
            const string sql = @"INSERT INTO dbo.TankFillingOperation
(OperationId, TankId, Mode, State, IsLiterCheck, InvoiceLineId, InvoiceTypeId, FuelTypeId, VehicleId,
 StartFuelHeight, StartWaterHeight, StartTemperature, EndFuelHeight, EndWaterHeight, EndTemperature,
 Started, DeliveryStarted, WaitingStarted, WaitingShouldEnd, LastError, UpdatedUtc)
VALUES
(@OperationId, @TankId, @Mode, @State, @IsLiterCheck, @InvoiceLineId, @InvoiceTypeId, @FuelTypeId, @VehicleId,
 @StartFuelHeight, @StartWaterHeight, @StartTemperature, @EndFuelHeight, @EndWaterHeight, @EndTemperature,
 @Started, @DeliveryStarted, @WaitingStarted, @WaitingShouldEnd, @LastError, GETUTCDATE())";
            using (SqlCommand command = new SqlCommand(sql, connection, transaction))
            {
                this.AddOperationParameters(command, operation);
                command.ExecuteNonQuery();
            }
        }

        private void Update(SqlConnection connection, SqlTransaction transaction, TankFillingOperation operation)
        {
            const string sql = @"UPDATE dbo.TankFillingOperation SET
 TankId = @TankId, Mode = @Mode, State = @State, IsLiterCheck = @IsLiterCheck, InvoiceLineId = @InvoiceLineId,
 InvoiceTypeId = @InvoiceTypeId, FuelTypeId = @FuelTypeId, VehicleId = @VehicleId,
 StartFuelHeight = @StartFuelHeight, StartWaterHeight = @StartWaterHeight, StartTemperature = @StartTemperature,
 EndFuelHeight = @EndFuelHeight, EndWaterHeight = @EndWaterHeight, EndTemperature = @EndTemperature,
 Started = @Started, DeliveryStarted = @DeliveryStarted, WaitingStarted = @WaitingStarted,
 WaitingShouldEnd = @WaitingShouldEnd, LastError = @LastError, UpdatedUtc = GETUTCDATE()
 WHERE OperationId = @OperationId";
            using (SqlCommand command = new SqlCommand(sql, connection, transaction))
            {
                this.AddOperationParameters(command, operation);
                command.ExecuteNonQuery();
            }
        }

        private void AddOperationParameters(SqlCommand command, TankFillingOperation operation)
        {
            this.AddParameter(command, "@OperationId", SqlDbType.UniqueIdentifier, operation.OperationId);
            this.AddParameter(command, "@TankId", SqlDbType.UniqueIdentifier, operation.TankId);
            this.AddParameter(command, "@Mode", SqlDbType.Int, (int)operation.Mode);
            this.AddParameter(command, "@State", SqlDbType.Int, (int)operation.State);
            this.AddParameter(command, "@IsLiterCheck", SqlDbType.Bit, operation.IsLiterCheck);
            object invoiceLineId = this.DatabaseGuid(operation.InvoiceLineId);
            object invoiceTypeId = this.DatabaseGuid(operation.InvoiceTypeId);
            object fuelTypeId = this.DatabaseGuid(operation.FuelTypeId);
            object vehicleId = this.DatabaseGuid(operation.VehicleId);
            this.AddParameter(command, "@InvoiceLineId", SqlDbType.UniqueIdentifier, invoiceLineId);
            this.AddParameter(command, "@InvoiceTypeId", SqlDbType.UniqueIdentifier, invoiceTypeId);
            this.AddParameter(command, "@FuelTypeId", SqlDbType.UniqueIdentifier, fuelTypeId);
            this.AddParameter(command, "@VehicleId", SqlDbType.UniqueIdentifier, vehicleId);

            Common.TankValues startValues = operation.StartValues;
            Common.TankValues endValues = operation.EndValues;
            object startFuelHeight = startValues == null ? (object)DBNull.Value : startValues.FuelHeight;
            object startWaterHeight = startValues == null ? (object)DBNull.Value : startValues.WaterHeight;
            object startTemperature = startValues == null ? (object)DBNull.Value : startValues.CurrentTemperatur;
            object endFuelHeight = endValues == null ? (object)DBNull.Value : endValues.FuelHeight;
            object endWaterHeight = endValues == null ? (object)DBNull.Value : endValues.WaterHeight;
            object endTemperature = endValues == null ? (object)DBNull.Value : endValues.CurrentTemperatur;
            this.AddParameter(command, "@StartFuelHeight", SqlDbType.Decimal, startFuelHeight);
            this.AddParameter(command, "@StartWaterHeight", SqlDbType.Decimal, startWaterHeight);
            this.AddParameter(command, "@StartTemperature", SqlDbType.Decimal, startTemperature);
            this.AddParameter(command, "@EndFuelHeight", SqlDbType.Decimal, endFuelHeight);
            this.AddParameter(command, "@EndWaterHeight", SqlDbType.Decimal, endWaterHeight);
            this.AddParameter(command, "@EndTemperature", SqlDbType.Decimal, endTemperature);
            object started = this.DatabaseDate(operation.Started);
            object deliveryStarted = this.DatabaseDate(operation.DeliveryStarted);
            object waitingStarted = this.DatabaseDate(operation.WaitingStarted);
            object waitingShouldEnd = this.DatabaseDate(operation.WaitingShouldEnd);
            object lastError = this.TrimError(operation.LastError);
            this.AddParameter(command, "@Started", SqlDbType.DateTime, started);
            this.AddParameter(command, "@DeliveryStarted", SqlDbType.DateTime, deliveryStarted);
            this.AddParameter(command, "@WaitingStarted", SqlDbType.DateTime, waitingStarted);
            this.AddParameter(command, "@WaitingShouldEnd", SqlDbType.DateTime, waitingShouldEnd);
            this.AddParameter(command, "@LastError", SqlDbType.NVarChar, lastError);
        }

        private object DatabaseGuid(Guid value)
        {
            if (value == Guid.Empty)
            {
                return DBNull.Value;
            }
            return value;
        }

        private object DatabaseDate(DateTime value)
        {
            if (value.Year < 2000)
            {
                return DBNull.Value;
            }
            return value;
        }

        private object TrimError(string error)
        {
            if (string.IsNullOrWhiteSpace(error))
            {
                return DBNull.Value;
            }
            if (error.Length <= 2000)
            {
                return error;
            }
            return error.Substring(0, 2000);
        }

        private void AddParameter(SqlCommand command, string name, SqlDbType type, object value)
        {
            SqlParameter parameter = new SqlParameter(name, type);
            if (type == SqlDbType.Decimal)
            {
                parameter.Precision = 18;
                parameter.Scale = 6;
            }
            if (type == SqlDbType.NVarChar)
            {
                parameter.Size = 2000;
            }
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        private TankFillingOperation ReadOperation(SqlDataReader reader)
        {
            TankFillingOperation operation = new TankFillingOperation();
            int operationIdOrdinal = reader.GetOrdinal("OperationId");
            int tankIdOrdinal = reader.GetOrdinal("TankId");
            int modeOrdinal = reader.GetOrdinal("Mode");
            int stateOrdinal = reader.GetOrdinal("State");
            int isLiterCheckOrdinal = reader.GetOrdinal("IsLiterCheck");
            operation.OperationId = reader.GetGuid(operationIdOrdinal);
            operation.TankId = reader.GetGuid(tankIdOrdinal);
            operation.Mode = (TankFillingData.DataModeEnum)reader.GetInt32(modeOrdinal);
            operation.State = (TankFillingOperationState)reader.GetInt32(stateOrdinal);
            operation.IsLiterCheck = reader.GetBoolean(isLiterCheckOrdinal);
            operation.InvoiceLineId = this.ReadGuid(reader, "InvoiceLineId");
            operation.InvoiceTypeId = this.ReadGuid(reader, "InvoiceTypeId");
            operation.FuelTypeId = this.ReadGuid(reader, "FuelTypeId");
            operation.VehicleId = this.ReadGuid(reader, "VehicleId");
            operation.StartValues = this.ReadValues(reader, "Start");
            operation.EndValues = this.ReadValues(reader, "End");
            operation.Started = this.ReadDate(reader, "Started");
            if (operation.StartValues != null)
            {
                operation.StartValues.LastMeasureTime = operation.Started;
            }
            operation.DeliveryStarted = this.ReadDate(reader, "DeliveryStarted");
            operation.WaitingStarted = this.ReadDate(reader, "WaitingStarted");
            operation.WaitingShouldEnd = this.ReadDate(reader, "WaitingShouldEnd");
            operation.LastError = this.ReadString(reader, "LastError");
            return operation;
        }

        private Common.TankValues ReadValues(SqlDataReader reader, string prefix)
        {
            string fuelColumnName = prefix + "FuelHeight";
            string waterColumnName = prefix + "WaterHeight";
            string temperatureColumnName = prefix + "Temperature";
            int fuelOrdinal = reader.GetOrdinal(fuelColumnName);
            if (reader.IsDBNull(fuelOrdinal))
            {
                return null;
            }
            Common.TankValues values = new Common.TankValues();
            values.FuelHeight = reader.GetDecimal(fuelOrdinal);
            values.WaterHeight = this.ReadDecimal(reader, waterColumnName);
            values.CurrentTemperatur = this.ReadDecimal(reader, temperatureColumnName);
            return values;
        }

        private Guid ReadGuid(SqlDataReader reader, string columnName)
        {
            int ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
            {
                return Guid.Empty;
            }
            return reader.GetGuid(ordinal);
        }

        private DateTime ReadDate(SqlDataReader reader, string columnName)
        {
            int ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
            {
                return DateTime.MinValue;
            }
            return reader.GetDateTime(ordinal);
        }

        private decimal ReadDecimal(SqlDataReader reader, string columnName)
        {
            int ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
            {
                return 0;
            }
            return reader.GetDecimal(ordinal);
        }

        private string ReadString(SqlDataReader reader, string columnName)
        {
            int ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
            {
                return string.Empty;
            }
            return reader.GetString(ordinal);
        }
    }
}
