using gView.Framework.Core.Data;
using gView.Framework.Core.FDB;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using System;
using System.Threading.Tasks;

namespace gView.Cmd.Fdb.Lib.Data;
internal class CreateFeatureClass
{
    public CreateFeatureClass()
    {

    }

    async public Task<bool> Create(IFeatureDataset featureDataset,
                             string fcName,
                             IGeometryDef gDef,
                             IFieldCollection fields,
                             BinaryTreeDef binaryTreeDef)
    {
        if (featureDataset.Database is not IFeatureDatabase fdb || fdb is not IFDBSpatialIndexMaintenance spatialIndex)
        {
            throw new Exception("Database is not a gView Feature Database");
        }

        int fcId = await fdb.CreateFeatureClass(
            featureDataset.DatasetName,
            fcName,
            gDef,
            fields);

        if (fcId < 0)
        {
            throw new Exception(fdb.LastErrorMessage);
        }

        // BinaryTree2 or the native index of the storage (PostGIS, SQL Server, SpatiaLite, GeoPackage)
        if (!await spatialIndex.ApplySpatialIndex(fcName, binaryTreeDef.Bounds, binaryTreeDef.MaxLevel))
        {
            string message = spatialIndex.LastErrorMessage;
            await fdb.DeleteFeatureClass(fcName);
            throw new Exception(message);
        }

        return true;
    }
}
